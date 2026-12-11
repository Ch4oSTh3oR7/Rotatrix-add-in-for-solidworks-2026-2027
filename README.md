# OpenAxis for SOLIDWORKS 0.3.0
Unofficial community fork of Chris Woodle's MIT-licensed OpenAxis SOLIDWORKS
integration. Uses OpenAxis 1.0; developed iteratively with Rotatrix 1.7.0 /
SOLIDWORKS 2025. The 0.3.0 release changes packaging/installers, not navigation.

**Start with [the illustrated installation and user manual](docs/OpenAxis-0.3.0-Manual.pdf).**

## Install (recommended)
1. Extract the entire ZIP into a writable folder. Close all SOLIDWORKS windows.
2. On a PC you administer, install the .NET 8+ SDK if necessary.
3. Right-click **INSTALL-ADMIN.cmd** > Run as administrator. The installer finds
   the local API redist folder (any drive), asks if multiple candidates exist,
   builds, and registers the add-in in a stable Program Files version folder.
   No manual unregister or cd needed for normal upgrades.
4. Launch Rotatrix and SOLIDWORKS; enable OpenAxis in Tools > Add-Ins.
5. Keep your existing working Rotatrix profile. For new setups, import
   rotatrix/solidworks-1.7-profile.yaml; if zero twist gain is rejected, use
   solidworks-1.7-profile-compatible.yaml. Keep the three profiles above generic ones.

Optional explicit API folder: INSTALL-ADMIN.cmd -ApiPath "X:\Programs\SOLIDWORKS\SOLIDWORKS\api\redist"
(from an elevated command prompt, or paste the folder when asked).
If Windows blocks a downloaded script on a personal PC, review the source and
unblock the ZIP in Properties before extracting. Do not circumvent company policy.

## Company PC (experimental, no admin)
Use only if approved by IT. The normal SOLIDWORKS discovery entry requires HKLM;
the per-user script cannot guarantee loading on an unprovisioned machine.
- Build on your home PC using INSTALL-ADMIN.cmd. Copy the complete extracted
  release including payload/OpenAxis.SolidWorks.dll (same version) using an
  approved transfer method. This avoids needing the .NET SDK on the company PC.
- Close SOLIDWORKS. Double-click INSTALL-PER-USER.cmd normally, not as admin.
- Start SOLIDWORKS normally. Run LOAD-PER-USER.cmd to request loading via the
  supported ISldWorks.LoadAddIn API. Repeat the load step on later launches if
  necessary. If it reports registration/policy failure or the add-in does not
  appear, stop and ask IT to run INSTALL-ADMIN.cmd. No elevation is attempted.
- UNINSTALL-PER-USER.cmd removes this user's registration. UNINSTALL-ADMIN.cmd
  unregisters the machine installation (admin). Build files/settings are retained.

## Build and resources
Both installers call installer/Install.ps1 and use the same source, profiles,
and version.txt. The admin path compiles the add-in with locally installed API
assemblies; those interop binaries are not included. Payload is generated
locally, never a separate branch. Windows PowerShell 5.1 and .NET Framework 4.8
are required. Build source is net48 with embedded interop types.

## License
MIT, see LICENSE. Original project: https://github.com/chriswoodle/openaxis-solidworks
