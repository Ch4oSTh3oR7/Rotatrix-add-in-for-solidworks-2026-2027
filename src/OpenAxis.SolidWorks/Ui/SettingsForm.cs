using System;
using System.Windows.Forms;

namespace OpenAxis.SolidWorks.Ui
{
    /// <summary>
    /// Configuration dialog: connection and the pivot the view rotates about. Built in code (no
    /// designer) to keep the project a single buildable unit.
    /// </summary>
    internal sealed class SettingsForm : Form
    {
        private readonly CheckBox _enabled;
        private readonly TextBox _serverUrl;
        private readonly ComboBox _pivot;
        private readonly NumericUpDown _partGain, _assemblyGain, _panGain, _zoomGain, _zoomDeadzone, _drawingMoveGain, _drawingViewGain;
        private readonly NumericUpDown _zoomEngage, _zoomRelease, _panTakeover, _panMemory,
            _inputIdleReset, _orbitRefocus, _drawingZoomRefocus, _orbitMarker, _manualMarker,
            _zoomDominance, _panDominance;
        private readonly CheckBox _drawMove;

        public SettingsForm(Settings s)
        {
            Text = "OpenAxis Settings  (v" + OpenAxisAddin.Version + ")";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new System.Drawing.Size(485, 690);

            var tabs=new TabControl { Dock=DockStyle.Fill };
            var general=new TabPage("General"); var tuning=new TabPage("Navigation tuning");
            tabs.TabPages.Add(general); tabs.TabPages.Add(tuning);
            var root=MakeLayout(general);
            var advanced=MakeLayout(tuning);

            // --- Connection ---
            root.Controls.Add(Header("Connection"));
            _enabled = new CheckBox { Text = "Enable OpenAxis navigation", Checked = s.Enabled, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
            root.Controls.Add(_enabled);
            root.Controls.Add(new Label { Text = "Server URL", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            _serverUrl = new TextBox { Text = s.ServerUrl, Width = 380 };
            root.Controls.Add(_serverUrl);

            // --- Pivot ---
            root.Controls.Add(Header("Orbit pivot"));
            _pivot = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            _pivot.Items.AddRange(new object[] { "Model center", "View target", "World center" });
            _pivot.SelectedIndex = (int)s.Fallback;
            _pivot.Enabled = true;
            root.Controls.Add(_pivot);

            root.Controls.Add(Header("Sensitivity (1.00 = standard)"));
            _partGain=AddGain(root,"Part rotation",s.PartGain);
            _assemblyGain=AddGain(root,"Assembly rotation",s.AssemblyGain);
            _panGain=AddGain(root,"Pan",s.PanGain);
            _zoomGain=AddGain(root,"Zoom",s.ZoomGain);
            _drawingMoveGain=AddGain(root,"Drawing annotation drag",s.DrawingMoveGain);
            _drawingViewGain=AddGain(root,"Drawing view drag",s.DrawingViewGain);
            _drawMove=new CheckBox { Text="BTN 2 moves a selected drawing object", Checked=s.MoveDrawingSelection, AutoSize=true };
            root.Controls.Add(_drawMove);

            advanced.Controls.Add(Header("Pan / zoom filtering"));
            _zoomDeadzone=AddGain(advanced,"Twist dead zone",s.ZoomDeadzone);
            _zoomDominance=AddNumber(advanced,"Zoom dominance ratio",s.ZoomDominance,0.5M,5M,0.05M,2);
            _panDominance=AddNumber(advanced,"Pan takeover ratio",s.PanDominance,0.5M,5M,0.05M,2);
            _zoomEngage=AddTime(advanced,"Zoom engage (ms)",s.ZoomEngageMs,0,500);
            _zoomRelease=AddTime(advanced,"Twist release (ms)",s.ZoomReleaseMs,0,500);
            _panTakeover=AddTime(advanced,"Pan takeover (ms)",s.PanTakeoverMs,0,500);
            _panMemory=AddTime(advanced,"Pan reversal protection (ms)",s.PanMemoryMs,0,500);
            _inputIdleReset=AddTime(advanced,"Input filter idle reset (ms)",s.InputIdleResetMs,50,2000);
            advanced.Controls.Add(new Label { Text="Larger reversal protection resists accidental twist during fast pan reversals.", MaximumSize=new System.Drawing.Size(420,0), AutoSize=true });
            advanced.Controls.Add(Header("Pivot and zoom timing"));
            _orbitRefocus=AddTime(advanced,"View target refocus pause (ms)",s.OrbitRefocusMs,50,3000);
            _drawingZoomRefocus=AddTime(advanced,"Drawing zoom refocus (ms)",s.DrawingZoomRefocusMs,50,3000);
            _orbitMarker=AddTime(advanced,"Orbit X minimum hold (ms)",s.OrbitMarkerMs,100,5000);
            _manualMarker=AddTime(advanced,"Manual focus X duration (ms)",s.ManualMarkerMs,100,5000);
            var reset=new Button { Text="Reset tuning defaults", AutoSize=true };
            reset.Click+=(sender,args)=> {
                var defaults=new Settings();
                _zoomDeadzone.Value=(decimal)defaults.ZoomDeadzone;
                _zoomDominance.Value=(decimal)defaults.ZoomDominance;
                _panDominance.Value=(decimal)defaults.PanDominance;
                _zoomEngage.Value=defaults.ZoomEngageMs; _zoomRelease.Value=defaults.ZoomReleaseMs;
                _panTakeover.Value=defaults.PanTakeoverMs; _panMemory.Value=defaults.PanMemoryMs;
                _inputIdleReset.Value=defaults.InputIdleResetMs; _orbitRefocus.Value=defaults.OrbitRefocusMs;
                _drawingZoomRefocus.Value=defaults.DrawingZoomRefocusMs; _orbitMarker.Value=defaults.OrbitMarkerMs;
                _manualMarker.Value=defaults.ManualMarkerMs;
            };
            advanced.Controls.Add(reset);

            // --- Buttons ---
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 88 };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 88 };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);

            var footer = new Label
            {
                Text = "OpenAxis for SOLIDWORKS  v" + OpenAxisAddin.Version,
                Dock = DockStyle.Bottom,
                Height = 22,
                TextAlign = System.Drawing.ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 0, 0),
                ForeColor = System.Drawing.SystemColors.GrayText,
            };

            Controls.Add(tabs);
            Controls.Add(buttons);
            Controls.Add(footer);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public void ApplyTo(Settings s)
        {
            s.Enabled = _enabled.Checked;
            s.ServerUrl = string.IsNullOrWhiteSpace(_serverUrl.Text) ? s.ServerUrl : _serverUrl.Text.Trim();
            s.Fallback = (PivotFallback)Math.Max(0, _pivot.SelectedIndex);
            s.PartGain=(double)_partGain.Value; s.AssemblyGain=(double)_assemblyGain.Value;
            s.PanGain=(double)_panGain.Value; s.ZoomGain=(double)_zoomGain.Value;
            s.MoveDrawingSelection=_drawMove.Checked;
            s.ZoomDeadzone=(double)_zoomDeadzone.Value; s.DrawingMoveGain=(double)_drawingMoveGain.Value;
            s.DrawingViewGain=(double)_drawingViewGain.Value;
            s.ZoomDominance=(double)_zoomDominance.Value; s.PanDominance=(double)_panDominance.Value;
            s.ZoomEngageMs=(int)_zoomEngage.Value; s.ZoomReleaseMs=(int)_zoomRelease.Value;
            s.PanTakeoverMs=(int)_panTakeover.Value; s.PanMemoryMs=(int)_panMemory.Value;
            s.InputIdleResetMs=(int)_inputIdleReset.Value; s.OrbitRefocusMs=(int)_orbitRefocus.Value;
            s.DrawingZoomRefocusMs=(int)_drawingZoomRefocus.Value;
            s.OrbitMarkerMs=(int)_orbitMarker.Value; s.ManualMarkerMs=(int)_manualMarker.Value;
        }

        private static TableLayoutPanel MakeLayout(TabPage page)
        {
            var root=new TableLayoutPanel { Dock=DockStyle.Fill, Padding=new Padding(12), ColumnCount=1, AutoScroll=true };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            page.Controls.Add(root);
            return root;
        }
        private static NumericUpDown AddGain(TableLayoutPanel root,string label,double value)
            => AddNumber(root,label,value,0.1M,3M,0.05M,2);
        private static NumericUpDown AddTime(TableLayoutPanel root,string label,int value,int min,int max)
            => AddNumber(root,label,value,min,max,5M,0);
        private static NumericUpDown AddNumber(TableLayoutPanel root,string label,double value,decimal min,decimal max,decimal step,int decimals)
        {
            var row=new FlowLayoutPanel { AutoSize=true, WrapContents=false, Margin=new Padding(0) };
            row.Controls.Add(new Label { Text=label, Width=255, TextAlign=System.Drawing.ContentAlignment.MiddleLeft });
            var n=new NumericUpDown { Minimum=min, Maximum=max, Increment=step, DecimalPlaces=decimals, Width=90, Value=Math.Max(min,Math.Min(max,(decimal)value)) };
            row.Controls.Add(n); root.Controls.Add(row); return n;
        }

        private static Label Header(string text) => new Label
        {
            Text = text,
            AutoSize = true,
            Font = new System.Drawing.Font(System.Drawing.SystemFonts.DefaultFont, System.Drawing.FontStyle.Bold),
            Margin = new Padding(0, 12, 0, 4),
        };
    }
}
