using System;
using System.Collections.Generic;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using OpenAxis.SolidWorks.Protocol;

namespace OpenAxis.SolidWorks.Navigation
{
    // OpenAxis 1.0: the host selects navigation policy and queries application facts.
    // COM reads/writes are confined to the SolidWorks UI thread.
    internal sealed class NavigationSession : IDisposable
    {
        private readonly ISldWorks _sw;
        private readonly OpenAxisClient _client;
        private readonly MainThread _main;
        private readonly Settings _settings;
        private readonly SwCameraController _camera;
        private readonly PivotResolver _pivots;
        private readonly PivotIndicator _indicator = new PivotIndicator();
        private readonly FocusMarker _focusMarker;
        private readonly Action<string> _log;
        private long _gesture = -1, _lastSeq = -1;
        private bool _locked, _disposed, _drawing;
        private int _virtualButtons;
        private bool _assembly;
        private IModelDoc2 _drawingMovedModel, _drawingSelectionDoc;
        private object _drawingSelection;
        private IAnnotation _drawingAnnotation;
        private IView _drawingMoveView;
        private bool _drawingMoveError;
        private double[] _lockedPivot;
        private IModelDoc2 _model;
        private IModelView _view;
        private SwCameraController.Pose? _pose;
        private string _docId = System.Guid.NewGuid().ToString();
        private readonly object _poseGate = new object();
        private IDictionary<string, object> _pending;
        private bool _scheduled;
        private long _wireGesture = -1;

        public NavigationSession(ISldWorks sw, OpenAxisClient client, MainThread main, Settings settings, Action<string> log)
        {
            _sw=sw; _client=client; _main=main; _settings=settings; _log=log;
            _camera=new SwCameraController((IMathUtility)sw.GetMathUtility(), log);
            _pivots=new PivotResolver(sw);
            _focusMarker=new FocusMarker((IMathUtility)sw.GetMathUtility(),log,settings);
            client.Connected += () => _main.Post(() => { if (!_disposed) { End(); _lastSeq=-1; _locked=false; _lockedPivot=null; _virtualButtons=0; UpdateContext(); } });
            client.Disconnected += () => { SetWireGesture(-1); _main.Post(() => { End(); _focusMarker.Hide(); _locked=false; _lockedPivot=null; _virtualButtons=0; FinishDrawingMove(); }); };
            client.MotionStart += id => { SetWireGesture(id); _main.Post(() => Start(id)); };
            client.MotionEnd += id => { lock (_poseGate) { if (_wireGesture==id) { _wireGesture=-1; _pending=null; } } _main.Post(() => { if (_gesture==id) End(); }); };
            client.Request += m => _main.Post(() => HandleRequest(m));
            client.CameraPose += QueuePose;
            client.CameraPivot += m => _main.Post(() => ShowPivot(m));
            client.Buttons += mask => _main.Post(() => OnButtons(mask));
        }

        public bool LockPivotActive => _locked;
        private string DocKind()
        {
            var model=_sw.ActiveDoc as IModelDoc2;
            if (model==null) return "none";
            switch ((swDocumentTypes_e)model.GetType())
            {
                case swDocumentTypes_e.swDocPART: return "part";
                case swDocumentTypes_e.swDocASSEMBLY: return "assembly";
                case swDocumentTypes_e.swDocDRAWING: return "drawing";
                default: return "none";
            }
        }
        public void UpdateContext()
        {
            if (_disposed) return;
            var kind=DocKind();
            var tags=new List<string>{"app.solidworks","doc."+kind,"navigation.hint.orbit"};
            if (kind=="drawing") { tags.Add("viewspace.2d"); tags.Add("workspace.drawing"); }
            else tags.Add("workspace.modeling");
            _client.SendTags(tags);
            _client.SendCapabilities("navigation");
            _log?.Invoke("Advertised navigation capability; tags="+string.Join(",",tags));
        }

        private void SetWireGesture(long id) { lock (_poseGate) { _wireGesture=id; _pending=null; } }
        private bool IsWireGesture(long id) { lock (_poseGate) return id>=0 && id==_wireGesture; }
        private void Start(long id)
        {
            End();
            if (_disposed || !IsWireGesture(id)) return;
            _gesture=id;
            _log?.Invoke("Motion start: "+id);
            try {
                _model=_sw.ActiveDoc as IModelDoc2;
                _view=_model?.ActiveView as IModelView;
                _drawing=DocKind()=="drawing";
                _assembly=DocKind()=="assembly";
                if (_view==null) { End(); return; }
            } catch (Exception ex) { _log?.Invoke("Gesture start: "+ex.Message); Cancel("no_view"); }
        }
        private void End()
        {
            _gesture=-1; _model=null; _view=null; _pose=null;
            try { _indicator.Hide(); } catch { }
        }
        private void Cancel(string reason)
        {
            if (_gesture>=0) _log?.Invoke("Motion cancel: "+reason);
            if (_gesture>=0) _client.Send(new Dictionary<string,object>{{"type","motion_cancel"},{"gesture_id",_gesture},{"reason",reason}});
            End();
        }
        private bool Current()
        {
            var active=_sw.ActiveDoc as IModelDoc2;
            return _model!=null && Equals(active,_model) && Equals(active.ActiveView,_view);
        }
        private static bool Finite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);
        private static bool ValidVec(double[] a) => a!=null && a.Length==3 && Array.TrueForAll(a, Finite);
        private static IDictionary<string,object> Map(IDictionary<string,object> m,string key)
            => m!=null && m.TryGetValue(key,out var v) ? v as IDictionary<string,object> : null;

        private void HandleRequest(IDictionary<string,object> m)
        {
            if (_disposed) return;
            long id=Msg.Int(m,"id",-1);
            if(id<0) return;
            if(Msg.Str(m,"method")!="navigation.query") { Error(id,"unsupported"); return; }
            var p=Map(m,"params");
            if(p==null) { Error(id,"bad_request"); return; }
            bool scoped=p.ContainsKey("gesture_id");
            long g=Msg.Int(p,"gesture_id",-1);
            try {
                if(scoped && (g!=_gesture || !IsWireGesture(g) || !Current())) { Error(id,"unavailable"); if(g==_gesture) Cancel("context_changed"); return; }
                var model=scoped?_model:_sw.ActiveDoc as IModelDoc2;
                var view=scoped?_view:model?.ActiveView as IModelView;
                var values=new Dictionary<string,object>();
                foreach(string name in Msg.StrList(p,"values")) {
                    object value=null;
                    try { value=Fact(name,model,view,scoped); } catch(Exception ex) { _log?.Invoke("Query "+name+": "+ex.Message); }
                    if(value!=null) values[name]=value;
                }
                var result=new Dictionary<string,object>{{"values",values}};
                // No genuine geometric hit testing in the original add-in; never fake a pick.
                // All standard 'first' pick candidates are therefore unavailable.
                if(p.ContainsKey("first")) result["first"]=null;
                _client.Send(new Dictionary<string,object>{{"type","response"},{"id",id},{"result",result}});
            } catch(Exception ex) { _log?.Invoke("Navigation query: "+ex.Message); Error(id,"unavailable"); }
        }
        private void Error(long id,string code) => _client.Send(new Dictionary<string,object>{
            {"type","response"},{"id",id},{"error",new Dictionary<string,object>{{"code",code}}}});
        private object Fact(string name,IModelDoc2 model,IModelView view,bool scoped)
        {
            if(name=="world.orientation") return new Dictionary<string,object>{
                {"forward",new double[]{0,0,-1}},{"up",new double[]{0,1,0}},{"handedness","right"}};
            if(model==null||view==null) return null;
            switch(name)
            {
                case "document.id": return _docId;
                case "camera.pose":
                    SwCameraController.Pose pose;
                    if(scoped && _pose.HasValue) pose=_pose.Value;
                    else {
                        var pr=_pivots.Resolve(model,view,_settings,_lockedPivot);
                        // The camera controller measures the true optical axis from the screen transform.
                        var center=pr.Point;
                        var controller=scoped?_camera:new SwCameraController((IMathUtility)_sw.GetMathUtility());
                        pose=controller.BeginGesture(view,center,pr.Diagonal);
                        if(scoped) _pose=pose;
                    }
                    if(!ValidVec(pose.T)||!ValidVec(pose.R)||!Finite(pose.OrthoExtent)||pose.OrthoExtent<=0) return null;
                    return new Dictionary<string,object>{{"t",pose.T},{"r",pose.R},{"ortho_extent",pose.OrthoExtent}};
                case "viewport.aspect": return NativeViewport.Aspect(view);
                case "camera.view_target":
                    if(scoped) {
                        if(!_pose.HasValue) {
                            var pr=_pivots.Resolve(model,view,_settings,_lockedPivot);
                            _pose=_camera.BeginGesture(view,pr.Point,pr.Diagonal);
                        }
                        return _camera.ViewTarget;
                    }
                    var targetController=new SwCameraController((IMathUtility)_sw.GetMathUtility());
                    var targetPivot=_pivots.Resolve(model,view,_settings,_lockedPivot);
                    targetController.BeginGesture(view,targetPivot.Point,targetPivot.Diagonal);
                    return targetController.ViewTarget;
                case "model.bounds":
                    var b=_pivots.ModelBox(model);
                    if(b==null||b.Length<6||!Array.TrueForAll(b,Finite)||b[0]>b[3]||b[1]>b[4]||b[2]>b[5]) return null;
                    return new Dictionary<string,object>{{"min",new[]{b[0],b[1],b[2]}},{"max",new[]{b[3],b[4],b[5]}}};
                case "navigation.preferences":
                    return new Dictionary<string,object>{{"lock_roll",DocKind()=="drawing"},{"lock_pitch",DocKind()=="drawing"},{"lock_yaw",DocKind()=="drawing"}};
                default: return null;
            }
        }

        private void QueuePose(IDictionary<string,object> m)
        {
            lock(_poseGate) {
                if(_wireGesture<0 || Msg.Int(m,"gesture_id",-1)!=_wireGesture) return;
                _pending=m;
                if(_scheduled) return;
                _scheduled=true;
            }
            _main.Post(ApplyPose);
        }
        private void ApplyPose()
        {
            IDictionary<string,object> m;
            lock(_poseGate) { m=_pending; _pending=null; _scheduled=false; }
            if(m==null||_disposed||!_pose.HasValue||!IsWireGesture(_gesture)||Msg.Int(m,"gesture_id",-1)!=_gesture) return;
            long seq=Msg.Int(m,"seq",-1);
            if(seq<=_lastSeq) return;
            try {
                if(!Current()||_camera.ViewChangedExternally()) { Cancel("context_changed"); return; }
                var t=Msg.Vec(m,"t",3); var r=Msg.Vec(m,"r",3); var extent=Msg.Number(m,"ortho_extent");
                if(!ValidVec(t)||!ValidVec(r)||!extent.HasValue||!Finite(extent.Value)||extent.Value<=0) return;
                bool changed=_camera.ApplyServerPose(t,r,extent,_drawing,
                    _assembly?_settings.AssemblyGain:_settings.PartGain,_settings.PanGain,_settings.ZoomGain,_settings,
                    _drawing && (_virtualButtons&4)!=0,
                    _drawing && (_virtualButtons&4)!=0 && _settings.MoveDrawingSelection ? (Func<double,double,bool>)MoveDrawingSelection : null,
                    !_drawing && !_locked && _settings.Fallback==PivotFallback.ViewTarget ? (Func<double[]>)RefreshOrbitPivot : null,
                    _drawing ? (Func<double[]>)DrawingZoomSelectionCenter : null);
                _pose=new SwCameraController.Pose { T=t, R=r, OrthoExtent=extent.Value };
                _lastSeq=seq;
                if(changed) {
                    if(_camera.LastFrameOrbit && !_locked && _settings.Fallback==PivotFallback.ViewTarget)
                        _focusMarker.KeepOrbitAlive();
                    else _focusMarker.Hide();
                    _model.GraphicsRedraw2();
                }
            } catch(Exception ex) { _log?.Invoke("Apply pose: "+ex.Message); Cancel("apply_failed"); }
        }
        private double[] RefreshOrbitPivot()
        {
            try {
                // Same selection-independent ray search as BTN4, including nearby
                // geometry if screen center itself is empty.
                var point=_pivots.Resolve(_model,_view,_settings,null).Point;
                if(ValidVec(point)) _focusMarker.ShowFor(_view,point,true);
                return point;
            } catch(Exception ex) { _log?.Invoke("Auto orbit focus: "+ex.Message); return null; }
        }
        private void ShowPivot(IDictionary<string,object> m)
        {
            try {
                if(_disposed||!IsWireGesture(_gesture)||Msg.Int(m,"gesture_id",-1)!=_gesture||!Current()) return;
                var point=Msg.Vec(m,"point",3);
                if(_pose.HasValue && ValidVec(point)) _camera.UpdateServerPivot(point);
                if(_settings.ShowPivotIndicator&&_pose.HasValue) { _indicator.Show(_view,_model,_camera.Anchor); }
            } catch(Exception ex) { _log?.Invoke("Pivot feedback: "+ex.Message); }
        }
        private void OnButtons(int mask)
        {
            if(_disposed||!_settings.Enabled) return;
            int pressed=mask&~_virtualButtons, released=_virtualButtons&~mask;
            _virtualButtons=mask;
            if(pressed!=0||released!=0) _log?.Invoke("Virtual buttons: "+mask);
            if((released&4)!=0) FinishDrawingMove();
            if((pressed&4)!=0) CaptureDrawingSelection();
            if((pressed&1)!=0) ResetPivot();
            if((pressed&2)!=0) FocusPivot();
        }
        public void ResetPivot()
        {
            if(_disposed) return;
            if(_gesture>=0) Cancel("pivot_changed");
            _locked=false; _lockedPivot=null;
            _pivots.InvalidateCenter();
            _focusMarker.Hide();
            _log?.Invoke("Pivot reset to configured model center.");
        }
        public void FocusPivot()
        {
            if(_disposed||!_settings.Enabled) return;
            try {
                var model=_sw.ActiveDoc as IModelDoc2;
                var view=model?.ActiveView as IModelView;
                if(model==null||view==null||model.GetType()==(int)swDocumentTypes_e.swDocDRAWING) return;
                var point=_pivots.FocusPoint(model,view,_settings);
                if(!ValidVec(point)) { _log?.Invoke("Focus pivot: no face found; current pivot unchanged."); return; }
                if(_gesture>=0) Cancel("pivot_changed");
                _lockedPivot=point; _locked=true;
                _focusMarker.ShowFor(view,point);
                _log?.Invoke($"Focus pivot: ({point[0]:G6},{point[1]:G6},{point[2]:G6})");
            } catch(Exception ex) { _log?.Invoke("Focus pivot: "+ex.Message); }
        }
        private static IAnnotation FindAnnotation(object obj)
        {
            if(obj is IAnnotation ann) return ann;
            if(obj is INote note) return note.GetAnnotation() as IAnnotation;
            if(obj is IDisplayDimension dim) return dim.GetAnnotation() as IAnnotation;
            if(obj is ITableAnnotation table) return table.GetAnnotation() as IAnnotation;
            // Many other drawing annotation interfaces expose GetAnnotation through COM.
            try { return ((dynamic)obj).GetAnnotation() as IAnnotation; } catch { return null; }
        }
        // Selection geometry is expressed in drawing-sheet metres. Do not select
        // or modify objects to discover the zoom anchor.
        private double[] DrawingZoomSelectionCenter()
        {
            try {
                var sel=(ISelectionMgr)_model.SelectionManager;
                if(sel==null) return null;
                int count=sel.GetSelectedObjectCount2(-1), valid=0;
                double x=0,y=0;
                for(int i=1;i<=count;i++) {
                    var obj=sel.GetSelectedObject6(i,-1);
                    double[] point=null;
                    if(obj is INote note) {
                        try {
                            var b=note.GetExtent() as double[];
                            if(b!=null && b.Length>=6 && Array.TrueForAll(b,Finite))
                                point=new[]{(b[0]+b[3])/2,(b[1]+b[4])/2,0.0};
                        } catch { /* use native annotation anchor */ }
                    }
                    if(point==null) {
                        var ann=FindAnnotation(obj);
                        if(ann!=null) point=ann.GetPosition() as double[];
                        if(ValidVec(point) && obj is ITableAnnotation table) {
                            // Table annotation origin is one of its four corner anchors.
                            // Use visible row and column dimensions to find its center.
                            try {
                                double w=0,h=0;
                                int rows=table.RowCount, cols=table.ColumnCount;
                                for(int j=0;j<rows;j++) h+=table.GetRowHeight(j);
                                for(int j=0;j<cols;j++) w+=table.GetColumnWidth(j);
                                int anchor=table.AnchorType;
                                if(Finite(w)&&Finite(h)&&w>=0&&h>=0&&anchor>=1&&anchor<=4)
                                    point=new[]{point[0]+((anchor==1||anchor==3)?w/2:-w/2),
                                        point[1]+((anchor==3||anchor==4)?h/2:-h/2),0.0};
                            } catch { /* use native annotation anchor */ }
                        }
                    }
                    if(!ValidVec(point)) {
                        var view=obj as IView ?? sel.GetSelectedObjectsDrawingView2(i,-1) as IView;
                        if(view!=null && !Equals(view,((IDrawingDoc)_model).GetFirstView())) {
                            var b=view.GetOutline() as double[];
                            if(b!=null && b.Length>=4 && Array.TrueForAll(b,Finite))
                                point=new[]{(b[0]+b[2])/2,(b[1]+b[3])/2,0.0};
                        }
                    }
                    if(ValidVec(point)) { x+=point[0]; y+=point[1]; valid++; }
                }
                return valid>0?new[]{x/valid,y/valid,0.0}:null;
            } catch(Exception ex) { _log?.Invoke("Drawing zoom selection: "+ex.Message); return null; }
        }
        private void CaptureDrawingSelection()
        {
            _drawingSelection=null; _drawingSelectionDoc=null; _drawingAnnotation=null; _drawingMoveView=null; _drawingMoveError=false;
            if(!_settings.MoveDrawingSelection||DocKind()!="drawing") return;
            try {
                var model=_sw.ActiveDoc as IModelDoc2;
                var sel=(ISelectionMgr)model.SelectionManager;
                int count=sel.GetSelectedObjectCount2(-1);
                if(count==0) return;
                // Even unsupported or multiple selections own BTN2; never pan the sheet
                // unexpectedly when the user's intent is to move selected geometry.
                _drawingSelectionDoc=model;
                if(count!=1) { _log?.Invoke("Drawing move: select one movable item."); return; }
                _drawingSelection=sel.GetSelectedObject6(1,-1);
                _drawingMoveView=_drawingSelection as IView;
                if(_drawingMoveView==null) _drawingAnnotation=FindAnnotation(_drawingSelection);
                int type=sel.GetSelectedObjectType3(1,-1);
                // Face/edge/vertex selections belong to a drawing view, not a movable
                // annotation. Resolve the owning view rather than moving model geometry.
                if(_drawingMoveView==null && _drawingAnnotation==null &&
                    (type==(int)swSelectType_e.swSelFACES || type==(int)swSelectType_e.swSelEDGES ||
                     type==(int)swSelectType_e.swSelVERTICES || type==(int)swSelectType_e.swSelCOMPONENTS)) {
                    _drawingMoveView=sel.GetSelectedObjectsDrawingView2(1,-1) as IView;
                }
                _log?.Invoke("Drawing selection type: "+type+
                    (_drawingMoveView!=null?" (owning view)":_drawingAnnotation!=null?" (movable annotation)":" (no movable API)"));
            } catch(Exception ex) { _log?.Invoke("Drawing selection capture: "+ex.Message); }
        }
        private bool MoveDrawingSelection(double dx,double dy)
        {
            if(!_drawing||_model==null||!Current()||!Equals(_model,_drawingSelectionDoc)) return false;
            if(_drawingSelection==null||_drawingMoveError) return true;
            try {
                var sel=(ISelectionMgr)_model.SelectionManager;
                if(sel==null||sel.GetSelectedObjectCount2(-1)!=1||
                    !Equals(sel.GetSelectedObject6(1,-1),_drawingSelection)) return true;
                // Views need a slightly more responsive drag than small annotations.
                double moveGain=_drawingMoveView!=null?_settings.DrawingViewGain:_settings.DrawingMoveGain;
                dx*=moveGain; dy*=moveGain;
                double len=Math.Sqrt(dx*dx+dy*dy);
                if(!Finite(len)||len<1e-9) return true;
                if(len>0.02) { dx*=0.02/len; dy*=0.02/len; }
                if(_drawingMoveView!=null) {
                    var view=_drawingMoveView;
                    var sheetView=((IDrawingDoc)_model).GetFirstView();
                    if(Equals(view,sheetView)||view.PositionLocked) return true;
                    var p=view.Position as double[];
                    if(p==null||p.Length<2) return true;
                    view.Position=new double[]{p[0]+dx,p[1]+dy};
                    _drawingMovedModel=_model;
                } else if(_drawingAnnotation!=null) {
                    var p=_drawingAnnotation.GetPosition() as double[];
                    if(!ValidVec(p)) return true;
                    _drawingAnnotation.SetPosition2(p[0]+dx,p[1]+dy,p[2]);
                }
                return true;
            } catch(Exception ex) {
                _drawingMoveError=true;
                _log?.Invoke("Drawing move: "+ex.Message); return true;
            }
        }
        private void FinishDrawingMove()
        {
            var model=_drawingMovedModel; _drawingMovedModel=null; _drawingSelection=null; _drawingSelectionDoc=null; _drawingAnnotation=null; _drawingMoveView=null;
            if(model!=null) try { model.EditRebuild3(); } catch { }
        }
        public void ToggleLockPivot()
        {
            if(_disposed) return;
            if(_locked) { _locked=false; _lockedPivot=null; return; }
            try {
                var model=_sw.ActiveDoc as IModelDoc2;
                var view=model?.ActiveView as IModelView;
                if(view==null) return;
                _lockedPivot=_pose.HasValue && Current() ? _camera.Anchor : _pivots.Resolve(model,view,_settings,null).Point;
                _locked=ValidVec(_lockedPivot);
            } catch(Exception ex) { _log?.Invoke("Pivot lock: "+ex.Message); }
        }
        public void OnDocumentChanged() { _pivots.InvalidateCenter(); _focusMarker.Hide(); FinishDrawingMove(); _virtualButtons=0; Cancel("context_changed"); _docId=System.Guid.NewGuid().ToString(); _locked=false; _lockedPivot=null; UpdateContext(); }
        public void Dispose() { _disposed=true; FinishDrawingMove(); End(); _focusMarker.Dispose(); }
    }
}
