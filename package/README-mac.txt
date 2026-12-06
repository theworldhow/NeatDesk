NeatDesk 1.0 - Smart File Organizer for macOS
Created by Ashok Kumar Venkatesan
=============================================

WHAT IT DOES
  Pick a messy folder (Desktop, Downloads, a project folder). NeatDesk reads
  the file names, works out what each file is about, and shows you exactly
  where every file would go. Nothing moves until you click Organize, and one
  click on Undo puts everything back.

HOW TO INSTALL
  1. Drag NeatDesk into the Applications folder in this window.
  2. First launch only: NeatDesk is not yet notarized by Apple, so macOS
     will block it. Do this once:
       - Open System Settings > Privacy & Security, scroll down and click
         "Open Anyway" next to the NeatDesk message, then confirm.
       - Or, in Terminal:  xattr -dr com.apple.quarantine /Applications/NeatDesk.app
  3. When you pick Desktop, Documents or Downloads, macOS asks for
     permission. Click Allow.

  Requires macOS 12 (Monterey) or later. Use the "arm64" download on
  Apple Silicon Macs (M1, M2, M3, M4...) and "x64" on Intel Macs.

HOW TO USE (3 buttons)
  1. Select Folder  - choose the folder to tidy.
  2. Analyze        - see the preview: File / Goes to / Why. Nothing is changed.
  3. Organize       - files move into folders inside the folder you chose.
  Undo              - restores the last run. History restores any earlier run.

HOW IT GROUPS FILES
  - Files about the same subject go together, whatever their type:
      "MDT Roadmap.key", "MDT Arch.png", "MDT Transaction.xlsx"  ->  MDT
  - Versions and series stay together:
      "Status Report Jan.docx", "Status Report Feb.docx"  ->  Status Report
  - Password and login files are kept apart in "Credentials".
  - Screenshots and screen recordings go to Screenshots; .dmg and .pkg
    installers go to Installers; software project folders move whole to
    Projects.

SAFETY
  - Preview first, always. Every move is recorded and can be undone.
  - Never overwrites a file. Never deletes a file.
  - Refuses system folders (/System, /Library, /Applications, ~/Library),
    your home folder itself, and the top level of any disk.
  - Leaves hidden files, .DS_Store, web shortcuts (.webloc) and the
    contents of existing folders alone. Only loose items at the top of the chosen folder
    are moved; existing subfolders are not reorganised.
  - Works fully offline. No file contents are read, nothing leaves your Mac.

GOOD TO KNOW
  - Try it first on a copy of a folder.
  - Settings and history live in ~/Library/Application Support/NeatDesk.
