using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swpublished;
using OpenAxis.SolidWorks.Navigation;
using OpenAxis.SolidWorks.Protocol;
using OpenAxis.SolidWorks.Ui;

namespace OpenAxis.SolidWorks
{
    /// <summary>
    /// OpenAxis SOLIDWORKS add-in entry point. Implements <see cref="ISwAddin"/>, registers the
    /// toolbar/menu, and owns the OpenAxis client + navigation session lifetime. SOLIDWORKS
    /// dispatches toolbar callbacks to the public <c>Cb*</c>/<c>En*</c> methods on this class by
    /// name (wired via <c>SetAddinCallbackInfo2</c>).
    /// </summary>
    [ComVisible(true)]
    [Guid(AddinGuid)]
    // AutoDispatch (not None): SOLIDWORKS passes this instance to SetAddinCallbackInfo2 marshaled
    // as IDispatch, and dispatches the toolbar Cb*/En* callbacks by name — both require the class
    // to expose an IDispatch. With ClassInterfaceType.None it exposes none, so SetAddinCallbackInfo2
    // throws InvalidCastException and no callback could ever fire.
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    [ProgId("OpenAxis.SolidWorks.Addin")]
    [DisplayName("OpenAxis")]
    [Description("Rotatrix / OpenAxis spatial-input camera navigation for SOLIDWORKS.")]
    public class OpenAxisAddin : ISwAddin
    {
        public const string AddinGuid = "B95C0D9F-8D61-4C4D-8590-D250AB69A0AD";

        /// <summary>
        /// The add-in version, read from the assembly (kept in sync with &lt;Version&gt; in the
        /// .csproj). Surfaced in the settings dialog and the startup log so the running build is
        /// identifiable from inside SOLIDWORKS.
        /// </summary>
        internal static string Version
        {
            get
            {
                var asm = System.Reflection.Assembly.GetExecutingAssembly();
                var attrs = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false);
                if (attrs.Length > 0)
                {
                    string v = ((System.Reflection.AssemblyInformationalVersionAttribute)attrs[0]).InformationalVersion;
                    // Strip any build metadata the SDK may append (e.g. "0.1.0+abcdef").
                    int plus = v.IndexOf('+');
                    return plus >= 0 ? v.Substring(0, plus) : v;
                }
                return asm.GetName().Version?.ToString() ?? "0.0.0";
            }
        }

        private const string AddinKeyFmt = @"SOFTWARE\SolidWorks\Addins\{{{0}}}";
        private const string StartupKeyFmt = @"Software\SolidWorks\AddInsStartup\{{{0}}}";

        private ISldWorks _sw;
        private int _cookie;
        private ICommandManager _cmdMgr;

        private Settings _settings;
        private MainThread _main;
        private OpenAxisClient _client;
        private NavigationSession _session;
        private CommandUi _ui;

        // ---- ISwAddin ------------------------------------------------------

        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            // First line, so the log confirms the add-in was even instantiated + called.
            Log("ConnectToSW entered (cookie=" + Cookie + ").");
            try
            {
                _sw = (ISldWorks)ThisSW;
                _cookie = Cookie;

                // Required so SOLIDWORKS routes command callbacks back to this instance.
                _sw.SetAddinCallbackInfo2(0, this, _cookie);
                _cmdMgr = _sw.GetCommandManager(_cookie);
                Log("SW handles acquired; building UI.");

                _settings = Settings.Load();
                _main = new MainThread();

                _ui = new CommandUi(_sw, this);
                _ui.Build(_cmdMgr);

                _client = new OpenAxisClient("SOLIDWORKS", _settings.ServerUrl);
                _client.Log += Log;
                _session = new NavigationSession(_sw, _client, _main, _settings, Log);

                HookDocumentEvents(true);

                if (_settings.Enabled)
                    _client.Start();

                Log("OpenAxis add-in connected (v" + Version + ").");
            }
            catch (Exception ex)
            {
                // Full detail (type + stack + inner) — Message alone hides the culprit.
                Log("ConnectToSW FAILED: " + ex.ToString());
            }
            return true;
        }

        public bool DisconnectFromSW()
        {
            try
            {
                HookDocumentEvents(false);
                _session?.Dispose();
                _client?.Dispose();
                _ui?.Remove(_cmdMgr);
                _main?.Dispose();
            }
            catch (Exception ex) { Log("DisconnectFromSW error: " + ex.Message); }

            if (_cmdMgr != null) { Marshal.ReleaseComObject(_cmdMgr); _cmdMgr = null; }
            _sw = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return true;
        }

        // ---- Document events -----------------------------------------------

        private void HookDocumentEvents(bool hook)
        {
            if (!(_sw is SldWorks events)) return;
            if (hook) events.ActiveModelDocChangeNotify += OnActiveDocChanged;
            else events.ActiveModelDocChangeNotify -= OnActiveDocChanged;
        }

        private int OnActiveDocChanged()
        {
            // Runs on the main thread; refresh tags / clear cached pivots for the new document.
            try { _session?.OnDocumentChanged(); } catch (Exception ex) { Log("doc change: " + ex.Message); }
            return 0;
        }

        // ---- Command callbacks (names referenced by CommandUi) -------------

        public void CbToggleEnabled()
        {
            _settings.Enabled = !_settings.Enabled;
            _settings.Save();
            if (_settings.Enabled) _client.Start();
            else _client.Stop();
            Log("OpenAxis " + (_settings.Enabled ? "enabled." : "disabled."));
        }

        public int EnToggleEnabled() => _settings.Enabled ? 3 : 1;   // 3 = selected+enabled

        public void CbToggleLockPivot()
        {
            _session?.ToggleLockPivot();
        }

        public int EnToggleLockPivot()
        {
            if (!_settings.Enabled || _sw.ActiveDoc == null) return 0;
            return (_session != null && _session.LockPivotActive) ? 3 : 1;
        }

        public void CbSettings()
        {
            try
            {
                using (var form = new SettingsForm(_settings))
                {
                    if (form.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    string oldUrl = _settings.ServerUrl;
                    bool wasEnabled = _settings.Enabled;
                    var oldFallback = _settings.Fallback;
                    form.ApplyTo(_settings);
                    _settings.Save();

                    // Reconnect if the endpoint changed; otherwise just refresh context.
                    if (!string.Equals(oldUrl, _settings.ServerUrl, StringComparison.Ordinal))
                    {
                        _session?.Dispose();
                        _client.Dispose();
                        _client = new OpenAxisClient("SOLIDWORKS", _settings.ServerUrl);
                        _client.Log += Log;
                        _session = new NavigationSession(_sw, _client, _main, _settings, Log);
                        if (_settings.Enabled) _client.Start();
                    }
                    else
                    {
                        if (wasEnabled != _settings.Enabled) { if (_settings.Enabled) _client.Start(); else _client.Stop(); }
                        if (oldFallback != _settings.Fallback) _session?.ResetPivot();
                        _session?.UpdateContext();
                    }
                }
            }
            catch (Exception ex) { Log("settings: " + ex.Message); }
        }

        public void CbResetPivot() => _session?.ResetPivot();
        public void CbFocusPivot() => _session?.FocusPivot();
        public int EnAlways() => 1;

        // ---- Logging -------------------------------------------------------

        // Log file lives next to the settings file: %APPDATA%\OpenAxis\solidworks-addin.log
        private static readonly string LogPath =
            System.IO.Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                "OpenAxis", "solidworks-addin.log");
        private static readonly object _logGate = new object();
        private static bool _logStarted;

        internal void Log(string message)
        {
            // Called from both the SOLIDWORKS main thread and the background WebSocket thread, so it
            // must not touch the (non-thread-safe, sometimes modal) SW API — only trace + file I/O.
            // View live with DebugView / the VS Output window (filter "[OpenAxis]"), or read the log
            // file, which also captures startup before a viewer is attached.
            try { System.Diagnostics.Trace.WriteLine("[OpenAxis] " + message); } catch { }

            try
            {
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff",
                    System.Globalization.CultureInfo.InvariantCulture) + "  " + message + System.Environment.NewLine;
                lock (_logGate)
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath));
                    if (!_logStarted || (System.IO.File.Exists(LogPath) && new System.IO.FileInfo(LogPath).Length >= 8 * 1024 * 1024))
                    {
                        System.IO.File.WriteAllText(LogPath, line);
                        _logStarted = true;
                    }
                    else System.IO.File.AppendAllText(LogPath, line);
                }
            }
            catch { /* logging must never throw into a SW callback */ }
        }

        // ---- COM registration ----------------------------------------------

        [ComRegisterFunction]
        public static void RegisterFunction(Type t)
        {
            string title = GetAttr<DisplayNameAttribute>(t)?.DisplayName ?? "OpenAxis";
            string desc = GetAttr<DescriptionAttribute>(t)?.Description ?? title;

            using (var key = Registry.LocalMachine.CreateSubKey(string.Format(AddinKeyFmt, t.GUID)))
            {
                key.SetValue(null, 0, RegistryValueKind.DWord);   // legacy flag
                key.SetValue("Title", title);
                key.SetValue("Description", desc);
            }
            using (var key = Registry.CurrentUser.CreateSubKey(string.Format(StartupKeyFmt, t.GUID)))
            {
                key.SetValue(null, 1, RegistryValueKind.DWord);   // load at startup
            }
        }

        [ComUnregisterFunction]
        public static void UnregisterFunction(Type t)
        {
            try { Registry.LocalMachine.DeleteSubKey(string.Format(AddinKeyFmt, t.GUID), false); } catch { }
            try { Registry.CurrentUser.DeleteSubKey(string.Format(StartupKeyFmt, t.GUID), false); } catch { }
        }

        // Note: fully-qualify System.Attribute — SolidWorks.Interop.sldworks also defines 'Attribute'.
        private static TAttr GetAttr<TAttr>(Type t) where TAttr : System.Attribute
        {
            var attrs = t.GetCustomAttributes(typeof(TAttr), false);
            return attrs.Length > 0 ? (TAttr)attrs[0] : null;
        }
    }
}
