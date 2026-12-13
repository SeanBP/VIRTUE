# Data2VIRTUE

These are examples of turning real experiment data into VIRTUE event files. Both use public ATLAS Open Data, so anyone can run them, and both write events for the ATLAS model that ships with VIRTUE Lite (`Models/CERN/ATLAS.json`). Use them as templates for converters for other experiments.

| Script | Input | Needs | What the events show |
|---|---|---|---|
| `atlas_jive2virtue.py` | JiveXML event-display files from the ATLAS masterclasses: real 2010–12 collisions at 7–8 TeV | Python 3, numpy | A full display: inner-detector tracks, calorimeter towers, muons through the spectrometer, muon-chamber hits, jets |
| `atlas_ntuple2virtue.py` | ROOT ntuples from the 2020 ATLAS Open Data release: real 2015–16 collisions at 13 TeV | Python 3, numpy, uproot (`pip install uproot awkward`) | The reconstructed objects only: lepton and photon tracks, electromagnetic deposits, jet cones, missing transverse energy |

The `examples/` folder holds output from both scripts. To view it, copy a file to `StreamingAssets/Events/` in a VIRTUE Lite build, then choose it there; the events line up with the ATLAS model.

## Getting the data

- **Masterclass JiveXML:** the ATLAS "ZPath 2015 Masterclass" datasets, [opendata.cern.ch/record/363](https://opendata.cern.ch/record/363) and the neighbouring records 353–389. Each `groupX.zip` holds 50 events, roughly 29 MB zipped.
  ```
  curl -LO https://opendata.cern.ch/record/363/files/groupF.zip && unzip groupF.zip -d groupF
  ```
- **13 TeV ntuples:** for example, the collection with at least four leptons, [opendata.cern.ch/record/15005](https://opendata.cern.ch/record/15005). The data files `data_A.4lep.root` to `data_D.4lep.root` are 30–140 kB each.
  ```
  for x in A B C D; do curl -LO https://opendata.cern.ch/record/15005/files/data_$x.4lep.root; done
  ```
  Other collections from the same release work the same way, because they all use the tree `mini`. For example, record 15006 holds diphoton events.

## Usage

```
# masterclass events: list the Higgs-like and Z candidates, then convert the ones you want
python3 atlas_jive2virtue.py --scan "groupF/*.xml"
python3 atlas_jive2virtue.py --out ATLAS_masterclass_events.json --title "ATLAS masterclass events (2012)" \
    --event "groupF/event044.xml:Higgs -> 4 muons" --event "groupF/event012.xml:Higgs -> 2 photons"

# 13 TeV ntuples: four-lepton events with a mass near the Higgs boson's
python3 atlas_ntuple2virtue.py data_*.4lep.root --m4l 115:135 --max-events 10 --out ATLAS_13TeV_4lep.json
```

These commands produced the files in `examples/`. `atlas_jive2virtue.py` accepts two more options: `--pt-min` (default 1 GeV) and `--max-tracks` both reduce the number of tracks if playback lags.

## How the conversion works

Everything in this section follows VIRTUE's event format. A copy of the format is in the user guide.

- **Frame and units.** Positions are in the ATLAS frame in mm (`"units": {"length": "mm"}`; angles in radians, `"angle": "rad"`), with x towards the centre of the LHC and y upward. VIRTUE mirrors x when it loads the file, as it does for the model.
- **Field.** VIRTUE propagates charged tracks as helices in a 2 T solenoid, set once for all tracks in the header's `defaults.tracks` (`B_field`, `B_field_direction`). `B_field_direction` is `[0, 0, -1]`; in VIRTUE's mirrored frame, this reproduces the curvature that ATLAS measures.
- **Where tracks stop.** The default `boundary` for all tracks encloses the whole detector, and each track's end time (`"time": [start, end]`) stops it in the right place:
  - inner-detector tracks stop at the transition radiation tracker (TRT), r = 1.08 m and |z| = 2.72 m; the scripts compute this point with the same helix VIRTUE uses;
  - muons continue as straight segments through the calorimeters and the muon spectrometer.
- **Muons beyond the inner detector.** The toroid magnets bend muons in the R–z plane, which a single solenoidal field can't reproduce. The JiveXML converter therefore follows the measured muon trajectory point by point. The ntuples contain no trajectory, so `atlas_ntuple2virtue.py` draws each muon straight out from the point where it leaves the inner detector.
- **Colours:**
  - **Tracks:** muons orange, electrons green, photons yellow. Other tracks are coloured by momentum on VIRTUE's blue-to-red scale.
  - **Calorimeter towers and deposits:** colour runs on a log scale of transverse energy.
  - **Jets:** translucent blue cones.
  - **Missing transverse energy:** a white line.
- **Event text.** `info_text` gives the candidate, its mass and the run and event numbers. VIRTUE shows it as an on-screen header.
