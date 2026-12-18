# VIRTUE

VIRTUE is a standalone customizable event display for collider experiments for desktop or virtual reality (VR). It features a simplified model of the ePIC detector for the future Electron-Ion Collider, along with simulated electron-proton collisions. New collision data and detector geometries can be uploaded into the program as JSON or FBX files within the application folder.

The application is available for free on [GitHub](https://github.com/SeanBP/VIRTUE), [Steam](https://store.steampowered.com/app/2728380/VIRTUE), [Google Play](https://play.google.com/store/apps/details?id=com.Quantanaut.VIRTUE&hl=en_US), and [Zenodo](https://doi.org/10.5281/zenodo.10372110). This GitHub repository hosts VIRTUE Lite, a lightweight edition of the full desktop application.

Note for macOS users: on first launch macOS may show a message stating it "could not verify" the application is free of malware. To open it, go to System Settings > Privacy & Security, scroll down, and click Open Anyway next to the VIRTUE Lite entry. This confirmation is only required the first time the application is opened.

Note for Windows users: on first launch Windows may show a message stating "Windows protected your PC". To open it, select "More info" and then "Run anyway". This confirmation is only required the first time the application is opened.

## Contents

- **Data2VIRTUE/** — Example converters from public ATLAS Open Data to VIRTUE event files: `atlas_jive2virtue.py` (masterclass JiveXML event displays, full tracks, calorimeter and muon hits) and `atlas_ntuple2virtue.py` (13 TeV ROOT ntuples, read with uproot), with example output in `examples/`.
- **VIRTUE Lite Builds/** — Pre-built VIRTUE Lite executables for Windows, macOS, and Linux, with the ePIC detector, its events and the EIC tours. `VIRTUE Lite Extra Content.zip` holds every other model, event and tour (the other accelerators and detectors, astrophysics and biochemistry): unzip it into VIRTUE's data folder, `Documents/VIRTUE` (`~/Documents/VIRTUE` on macOS and Linux), and its files appear in the file lists, marked `user`.
- **VIRTUE Preview/** — `virtue_preview.py`, an ultra-lightweight VIRTUE: renders a model, event and tour file to one image per tour scene (or VIRTUE's default view), with VIRTUE's geometry, draw order, orthographic scenes and tour text. Needs only Python 3, numpy and matplotlib.
- **VIRTUE Scripts/** — Mirrored C# source scripts from each of the four platform Unity projects (Mobile, Lite, Desktop, VR), included for reference and customization.
- **VIRTUE_User_Guide_V4_0_0.pdf** — The full user guide, covering system requirements, the JSON event/model/tour file formats, and how to build the Unity projects.
