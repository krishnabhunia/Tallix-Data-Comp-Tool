# Changelog

## Next version (not released yet)

### New

- The app is now called **Tallix**: the main window, About, the installers, the Start menu shortcut and the documents use the new name. The file names of the downloads, the installed exe and the settings folders keep the old name, so copies that are already installed keep updating themselves and keep their settings. <!-- closes: #129 -->
- Every workbook chooser opens any Excel-type file: `.xlsx`, `.xlsm`, `.xltx`, `.xltm`, `.xls`, `.xlsb`, `.csv`, `.tsv` and `.txt`. The separator and encoding of a text file are detected. An `.xls`, `.xlsb` or text file is read as values, so formatting and layout are compared only between `.xlsx`-type files. Two folders finds each workbook whichever of these extensions it has.
- **Compare workbooks › Values** no longer takes the first sheet without asking: after Load, **Source sheet** and **Target sheet** list every usable sheet of both files. The Target sheet with the Source sheet's name is chosen for you, and ticked keys and columns that still exist stay ticked when you change a sheet.
- **Export › From a workbook** has an **Output columns** list: Move up and Move down change a column's position in the new file, typing in the list renames its header, and unticking a column leaves it out. The new file can be an `.xlsx` or a `.csv`.
- **Export › From a database** has **Arrange columns…**: click a table to reorder, rename or leave out its columns in the Excel file.

- Settings now has two tabs, **Update** and **Downgrade**, instead of one Updates list. Update shows only newer versions (filters All, New Release, Beta Updates); Downgrade shows only older ones (All Older Version, Old Beta Version, Old Release Version). The newest release in the list is selected for you. A release update installs straight away; a beta update and every downgrade ask first. <!-- closes: #125 -->

### Fixed

- Tallix no longer opens with **Update preferences could not be loaded safely … Unrecognized element 'setting'** after it updates itself to a version it has used before, most often a beta followed by the normal release with the same number (4.10.0-beta001, then 4.10.0). The updater now writes the settings file the same way whether or not it already exists, and a file an earlier update left in that state is rebuilt when Tallix starts: only its line breaks change, never a saved value. <!-- closes: #131 -->
- Added optional public-trust Authenticode signing and verification for future Windows portable, installed application, setup and uninstall executables. Enabled signing fails closed; unsigned builds are explicitly identified. A real certificate and protected CI provider/runner setup are still required. Signing does not guarantee SmartScreen reputation or suppress every warning. <!-- closes: #113 -->

### Changed

- Export › From a workbook now lists every sheet with its column and row counts and a header row choice, finds and orders columns, keeps all rows, the top N rows or the top N % (rounded up), previews the first 5 rows, and saves to a new workbook with or without the cell formatting. Formulas are saved as values and the source workbook is never changed. <!-- closes: #127 -->
- Validate the exact signing handoff and final updater-compatible package, run Windows rejection tests, and compute download hashes after signing. Existing releases remain unchanged.
- Reconcile the certificate-store pipeline with the SSL.com backend merged in PR #115. Only one signing backend handles a release; status reports its actual coverage and selected-backend failures block publication.
- Preserve the unsigned MSIX submission package added in PR #118 through signing handoff and publication. Its bytes are hash-bound and it stays outside the portable updater ZIP; EXE signing does not imply Microsoft Store certification.
