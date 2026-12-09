# Updating SPI from the application

## First upgrade

Older versions do not have an update page. Install the first updater-enabled release manually from this repository's **Releases** page once. In the workspace interface, open **Settings > Preferences, rules & updates**, then the **Update** or **Downgrade** tab, alongside General and Comparison rules; no extra update form is opened. (Before UD1 this was a single **Updates** tab; before the rail redesign also **Help > Check for updates**.) Earlier updater-enabled builds use **File > User Settings > Updates**.

## Upgrading from the earlier updater

This unified page replaces the earlier separate Update window and startup/background/install-on-close coordinator. Starting or closing SPI does not check, download or install an update; each operation now follows your explicit selection and confirmation.

When the new per-install preference snapshot does not exist, the old `%AppData%\SPI Data Comparison Tool\updates.json` is read without modifying it. Legacy **Stable** becomes **Normal**. Legacy **Beta** included stable and beta releases, so it becomes **All releases**, not the new beta-only filter. An existing new-format snapshot always takes precedence. Invalid, inaccessible or oversized legacy preferences are ignored with a notice in Updates and a Normal default; other application preferences are not reset. The old `InstallSilently` choice and queued downloads are not imported or executed.

The installer still accepts the earlier updater's `/RELAUNCH=1` request for backward compatibility. The current helper does not request that installer launch: it verifies the installed executable first, then restarts SPI itself.

## Update and Downgrade are two tabs (UD1)

Settings has two separate tabs, **Update** and **Downgrade** (design UD1, approved 3 Dec 2026). Neither opens a new window.

| SrNo. | Tab | Lists | Filters | Question before installing |
|---|---|---|---|---|
| 1 | Update | Only versions newer than the running one | **All** · **New Release** · **Beta Updates** | None for a release; one question for a beta |
| 2 | Downgrade | Only versions older than the running one | **All Older Version** · **Old Beta Version** · **Old Release Version** | Always |

The running version is in neither list. A build whose version is not a published one (a manual build) lists every version in Update and none in Downgrade. The Update tab remembers its filter per installation in the old channel setting (**Normal** = New Release, **Beta** = Beta Updates, **All** = All); Downgrade always opens on **All Older Version**. SPI has no automatic update checks, so nothing needs pausing after a downgrade.

## Choose the version yourself

1. In **Update** or **Downgrade**, choose a filter.
2. Select **Check for updates** (Downgrade: **Check for older versions**). The application does not check on startup or merely when you open Settings.
3. The newest release in the list is selected for you (if the list has no release, its newest line); select another line to change it. The list shows the channel, publication date, latest/earlier-beta labels and release notes.
4. Select **Download selected**. You can cancel the operation. A complete, matching SHA-256 checksum is required before installation becomes available: from 4.6.0 the release has one file, the zip, checked against the SHA-256 digest GitHub publishes for it; older releases are checked against their `.zip.sha256` file.
5. Save your work, close all data workspaces and the **Connection profiles** task, and close other copies of SPI. The Settings workspace may remain open with only its preferences task loaded. Select **Install & restart** (Downgrade: **Downgrade & restart**). A release update starts at once; a beta update and every downgrade show the selected-version confirmation first, and downgrades are explicitly identified.

Only published releases with compatible assets from `krishnabhunia/SPI-Data-Comp-Tool` are shown. Drafts, manual builds, missing-asset releases and unrecognised/four-part version tags are excluded. `2.6.0` ranks above `2.6.0-beta002`, which ranks above `2.6.0-beta001`; version comparison is numeric, not alphabetical. The current application version comes from build metadata, not the executable filename.

Historical betas remain available for deliberate selection, but a high version number alone does not make an old beta current. **Latest beta** must be newer by version and publication time than the newest compatible normal release. Betas that are not demonstrably newer than that normal release are marked **Earlier beta** and carry an additional warning in their notes and installation confirmation. This prevents an old experimental major-version beta from being presented as the newest recommended beta after a later normal release.

## Installed and portable copies

| Running copy | Selected download | What happens |
|---|---|---|
| Per-user MSI (4.6.0+) | The release zip; `windows-msi/SPI_Data_Comp_Tool_<version>_x64.msi` is read out of it | `msiexec /i … /passive` upgrades the MSI copy in place (no admin rights). The application restarts only after the MSI succeeds, the folder is still registered as the MSI copy and the executable version is verified. Releases before 4.6.0 have no MSI and cannot be selected by an MSI copy. |
| Registered 64-bit installation | The release zip's `windows-x64/` setup (older releases: the separate `_x64_setup.exe`) | The existing installer updates the same directory with the same per-user/all-users scope. Normal Windows User Account Control and SmartScreen checks still apply. The application restarts only after setup succeeds and the executable version is verified. |
| Portable copy | The selected version's `.zip` | The application's executable (and, for releases before 4.6.0, its configuration) is staged and replaced. When the new release is a single exe, an older `.exe.config` beside the app is backed up and removed, and restored if the update fails. The exact historical report-file allowlist is also accepted when present in a selected older package, preserving downgrade compatibility. The current executable filename is retained, even if it contains an older version number. Unknown/user files are not deleted. A portable copy is not converted to an installed copy. |

Install detection uses the exact Inno Setup application identifier and installation directory, or the MSI's `HKCU\Software\SPI Data Comp Tool\MSI\InstallLocation`, not just a folder name or the presence of an uninstaller. A folder claimed by both is refused. An installed update requires 64-bit Windows; the existing portable application is Any CPU. If a portable folder is not writable, move/extract the portable application to a user-writable location and update there; the updater does not circumvent filesystem permissions.

### Compatibility after SQL Scripts retirement

New source trees, application build output and installers contain no SQL report templates. From 4.6.0 the portable distribution is one exe with no compatibility files. **Portable copies of 4.5.x and older cannot update themselves to 4.6.0** (their updater requires the old `.exe.config` and two empty compatibility files): download the 4.6.0 zip once by hand and replace the exe; later updates work from inside the app again.

The current updater accepts a portable archive containing only the executable, with or without its configuration. For downgrades, it retains the exact allowlist of 19 historical report filenames; if any such entries exist, both `instrument.txt` compatibility paths are required. Existing file replacement, backup and rollback rules still apply. The removal does not perform a cleanup of report folders or files already present in a user's installation or portable directory.

## Preferences and data

The updater preserves only these application preferences:

- The connection-profile file **path**, `ProfilePathUser`.
- The comparison-rules file **path**, `RuleFilePath`.
- The two Excel-export options, `EPPlus_Excel_Save` and `XL_Excel_Save`.
- The Update tab's filter (stored as the Normal/Beta/All setting).

It does not back up connection-profile contents, database passwords, workbooks, unsaved results or database contents. Back up those separately as appropriate. Preferences use an atomic, per-installation cache under `%LocalAppData%\SPI Data Comp Tool\Updates`. A bounded settings bridge copies the four known application preferences to the selected version's `user.config` location, including when returning to older versions that predate the updater. Unknown settings are not imported from a backup, and existing unrelated settings are preserved. Invalid settings paths or malformed configuration stop the update rather than silently resetting preferences.

### A settings file left by an update of 4.10.0 or earlier

When the selected version's `user.config` already existed (a beta followed by the normal release with the same number, or a version used before), the updater of 4.10.0 and earlier rewrote each preference on one line. The .NET settings reader cannot read `</value></setting>` without a line break, so the next start showed *Update preferences could not be loaded safely … Unrecognized element 'setting'* and switched update installation off for that session.

| SrNo. | Version you run | What happens |
|---|---|---|
| 1 | Any version after 4.10.0 | The file is rebuilt when Tallix starts, before the first setting is read. Only the line breaks between elements change; no saved value changes, and a file that is not in exactly this state is left alone. Updates made by this version write the normal layout whether or not the file exists. |
| 2 | 4.10.0 | Close Tallix, open `%LocalAppData%\Krishna_Bhunia`, open the folder whose name starts with `SPI_Data_Comp_Tool.exe_Url_`, then `4.10.0.0`, and rename `user.config` to `user.config.old`. The next time it starts, Tallix reads the preferences back from its own copy under `%LocalAppData%\SPI Data Comp Tool\Updates`, or from the previous version's settings when that copy does not exist. |

The update helper waits for the exact parent process to exit; it does not kill it. Other data workspaces and profile tasks block handoff even when their pages are hidden; switching to Updates is not the same as closing those tasks. Background workers inside hosted pages remain part of the busy check. Use **Close task** for Connection profiles and close each data workspace, leaving only the Settings preferences task. Save/close other SPI processes too: portable file locks fail safely, and setup is told not to force-close other applications.

## Verification and limitations

- Release metadata and downloads use HTTPS with a repository-specific source and a restricted GitHub asset redirect list. There is no GitHub token prompt and no private-repository authentication flow.
- Metadata, checksums, downloads and archive expansion have size/time limits. A check reads up to 1,000 published-release records; reaching that limit is reported explicitly rather than showing an incomplete list as complete.
- Downloads are streamed to a unique cache directory and checked against the release's SHA-256 manifest. Installation rechecks the package before using it. Cancelled/incomplete downloads are removed; a feed instance cleans up only its own download directories when Settings closes.
- ZIP entries are validated before applying files: traversal, unexpected files, duplicate destinations, alternate data streams, links and excessive sizes are rejected. The ZIP's known installer sibling is validated but never applied by the portable route.
- Windows builds remain **unsigned** until a real public-trust certificate and secure CI provider are configured. Release notes identify the actual signing status; PR builds are unsigned. Optional enabled signing verifies the portable app, installed app, setup and uninstall executables before publication. See [certificate and CI setup](WINDOWS_SIGNING.md). SHA-256 detects corruption or a manifest mismatch; it is **not** publisher/code-signing authentication. Signing cannot guarantee SmartScreen reputation. Never bypass an unexpected Windows warning automatically. A compromised repository or release account remains outside this integrity guarantee.
- The application requires .NET Framework 4.8 or later. The installer checks that prerequisite before changing application files; portable update preflight checks the declared runtime in the downloaded configuration. When upgrading from an older portable build, install .NET Framework 4.8 first or use the installer: older updater code cannot perform the new check. See [migration guidance](FRAMEWORK_MIGRATION.md). Runtime configuration retains strong cryptography and operating-system-selected TLS without changing machine-wide registry settings or disabling certificate verification.
- Downgrading to a version without this feature removes the update page. A later upgrade from that older version requires manual installation again.
- The configured offline workspace checks cover a preferences-only Settings workspace, a hidden profile page and hosted background workers. They validate installation eligibility without installing a release; inspect the exact commit's Actions result rather than treating this guide as a passing test record.

## If installation does not finish

No failed download is offered for installation. If handoff cannot start, SPI remains open and shows the error. Once handoff succeeds, SPI closes and the isolated helper performs the update.

The helper retains its task-owned staging directory on failure. It contains `update.log`, `result.txt`, preference-only snapshots and, for portable changes, a `backup` directory; setup attempts also use `setup.log`. The failure message identifies that location. Do not delete it while investigating. Portable copy failures attempt to restore only the application files changed in that attempt; if restoration is blocked, the backup remains available for manual recovery. Installed-copy failures are not presented as an automatic rollback: do not assume a cancelled/failed installer left every file unchanged. Inspect the log and, if needed, manually reinstall the desired published version into the same directory.

The helper does not force a reboot or restart an uncertain installation after an error. Successful verified installation restarts SPI normally. User Account Control, SmartScreen, antivirus interference, old Windows/runtime combinations and real-user upgrade/downgrade acceptance still need manual verification; automated tests use synthetic files and fake release services, not production data.
