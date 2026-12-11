using System;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace OpenAxis.SolidWorks.Ui
{
    /// <summary>
    /// Builds the OpenAxis command group (toolbar + menu) and maps its buttons to callback
    /// methods on <see cref="OpenAxisAddin"/>. SOLIDWORKS dispatches clicks and enable-state
    /// queries to the add-in by <em>method name string</em> (wired up via
    /// <c>SetAddinCallbackInfo2</c>), so the strings here must match public methods on the
    /// add-in exactly.
    /// </summary>
    internal sealed class CommandUi
    {
        // Arbitrary but stable group id and per-command user ids.
        private const int GroupId = 0x0A15;   // "OA15"

        // ImageListIndex values line up with IconFactory.Glyphs order.
        // (Index 1, the orbit glyph, is used only as the group's main icon — see IconFactory.)
        private const int IconPower = 0;
        private const int IconLock = 2;
        private const int IconGear = 3;

        private readonly ISldWorks _sw;
        private readonly OpenAxisAddin _addin;
        private ICommandGroup _group;
        private readonly System.Collections.Generic.List<int> _cmdIndexes = new System.Collections.Generic.List<int>();

        public CommandUi(ISldWorks sw, OpenAxisAddin addin)
        {
            _sw = sw;
            _addin = addin;
        }

        public void Build(ICommandManager cmdMgr)
        {
            var (iconList, mainList) = IconFactory.Generate();

            int errors = 0;
            _group = cmdMgr.CreateCommandGroup2(GroupId, "OpenAxis", "OpenAxis spatial navigation",
                "Rotatrix / OpenAxis camera navigation", -1, true, ref errors);

            _group.IconList = iconList;
            _group.MainIconList = mainList;

            const int both = (int)swCommandItemType_e.swMenuItem | (int)swCommandItemType_e.swToolbarItem;

            // AddCommandItem2 returns the command index within the group; keep them to resolve
            // runtime command IDs for the command tabs below.
            _cmdIndexes.Clear();
            _cmdIndexes.Add(_group.AddCommandItem2("Enable OpenAxis", -1,
                "Enable or disable OpenAxis trackball navigation",
                "OpenAxis: enable/disable", IconPower,
                nameof(OpenAxisAddin.CbToggleEnabled), nameof(OpenAxisAddin.EnToggleEnabled), 1, both));

            _cmdIndexes.Add(_group.AddCommandItem2("Lock current pivot", -1,
                "Lock or clear the last pivot selected by Rotatrix",
                "OpenAxis: lock pivot", IconLock,
                nameof(OpenAxisAddin.CbToggleLockPivot), nameof(OpenAxisAddin.EnToggleLockPivot), 3, both));

            _cmdIndexes.Add(_group.AddCommandItem2("OpenAxis settings...", -1,
                "Configure OpenAxis navigation",
                "OpenAxis: settings", IconGear,
                nameof(OpenAxisAddin.CbSettings), nameof(OpenAxisAddin.EnAlways), 4, both));

            _cmdIndexes.Add(_group.AddCommandItem2("Reset model pivot", -1,
                "Restore the configured whole-model orbit pivot", "OpenAxis: Reset pivot", IconLock,
                nameof(OpenAxisAddin.CbResetPivot), nameof(OpenAxisAddin.EnAlways), 5, both));
            _cmdIndexes.Add(_group.AddCommandItem2("Focus face pivot", -1,
                "Orbit around selected face or the closest face near the viewport center", "OpenAxis: Focus face", 1,
                nameof(OpenAxisAddin.CbFocusPivot), nameof(OpenAxisAddin.EnAlways), 6, both));
            _group.HasToolbar = true;
            _group.HasMenu = true;
            _group.Activate();

            // Show the toolbar in Part, Assembly and Drawing document windows.
            AddToTabs(cmdMgr);
        }

        private void AddToTabs(ICommandManager cmdMgr)
        {
            // CommandID is an indexed property: map each stored command index to its runtime ID.
            int[] cmdIds = new int[_cmdIndexes.Count];
            for (int i = 0; i < cmdIds.Length; i++)
                cmdIds[i] = _group.CommandID[_cmdIndexes[i]];

            int[] docTypes =
            {
                (int)swDocumentTypes_e.swDocPART,
                (int)swDocumentTypes_e.swDocASSEMBLY,
                (int)swDocumentTypes_e.swDocDRAWING,
            };

            foreach (int docType in docTypes)
            {
                try
                {
                    // SOLIDWORKS persists command tabs across sessions, so a reload finds the old
                    // tab. Clear its existing boxes first, otherwise every load stacks another copy
                    // of the buttons onto the ribbon (the duplicate-controls bug).
                    ICommandTab tab = cmdMgr.GetCommandTab(docType, "OpenAxis");
                    if (tab != null)
                    {
                        if (tab.CommandTabBoxes() is object[] oldBoxes)
                            foreach (CommandTabBox b in oldBoxes)
                                tab.RemoveCommandTabBox(b);
                    }
                    else
                    {
                        tab = cmdMgr.AddCommandTab(docType, "OpenAxis");
                    }
                    if (tab == null) continue;

                    ICommandTabBox box = tab.AddCommandTabBox();
                    var styles = new int[cmdIds.Length];
                    for (int i = 0; i < styles.Length; i++)
                        styles[i] = (int)swCommandTabButtonTextDisplay_e.swCommandTabButton_TextBelow;
                    box.AddCommands(cmdIds, styles);
                }
                catch (Exception ex)
                {
                    _addin.Log("Could not add command tab for docType " + docType + ": " + ex.Message);
                }
            }
        }

        public void Remove(ICommandManager cmdMgr)
        {
            try { cmdMgr?.RemoveCommandGroup2(GroupId, false); } catch { }
            _group = null;
        }
    }
}
