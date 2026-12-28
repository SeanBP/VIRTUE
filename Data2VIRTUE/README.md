# Data2VIRTUE

These are examples of turning real experiment data into VIRTUE event files. The two ATLAS converters use public ATLAS Open Data, so anyone can run them, and both write VIRTUE 4.0.0 world files whose events line up with the ATLAS model that ships with VIRTUE (`Particle Physics/CERN/LHC/ATLAS Model.vworld.json`). The model isn't generated: each file includes it. The shared writer, `vworld.py`, holds the parts every detector needs (helix tracks, towers, jet cones, hits, the include), so use it and the two scripts as templates for converters for other experiments. The third script, `proton_beam_scan.py`, builds a picture of the proton from published fits, so it can be rerun as new measurements, such as the EIC's, refine them.

| Script | Input | Needs | What the events show |
|---|---|---|---|
| `atlas_jive2virtue.py` | JiveXML event-display files from the ATLAS masterclasses: real 2010–12 collisions at 7–8 TeV | Python 3, numpy | A full display: inner-detector tracks, calorimeter towers, muons through the spectrometer, muon-chamber hits, jets |
| `atlas_ntuple2virtue.py` | ROOT ntuples from the 2020 ATLAS Open Data release: real 2015–16 collisions at 13 TeV | Python 3, numpy, uproot (`pip install uproot awkward`) | The reconstructed objects only: lepton and photon tracks, electromagnetic deposits, jet cones, missing transverse energy |
| `proton_beam_scan.py` | Published parton fits as LHAPDF grid files (unpolarized and helicity PDFs) | Python 3, numpy | The proton as the collision energy rises from 0 to the EIC and back, polarized and unpolarized: a point charge, then three quarks, then a sea of quarks and gluons that fills the proton |

The `examples/` folder holds output from both scripts. To view a file, copy it into VIRTUE's data folder (`Documents/VIRTUE/`), for example next to the built-in ATLAS files in `Documents/VIRTUE/Particle Physics/CERN/LHC/`, then choose it in the file menu. Its include, `/Particle Physics/CERN/LHC/ATLAS Model.vworld.json`, starts with `/`, so it resolves from the root of the data folder wherever the file sits. If the data folder has no ATLAS model, VIRTUE uses the app's own.

## Getting the data

- **Masterclass JiveXML:** the ATLAS "ZPath 2015 Masterclass" datasets, [opendata.cern.ch/record/363](https://opendata.cern.ch/record/363) and the neighboring records 353–389. Each `groupX.zip` holds 50 events, roughly 29 MB zipped.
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
python3 atlas_jive2virtue.py --out ATLAS_masterclass.vworld.json --title "ATLAS masterclass events (2012)" \
    --event "groupF/event044.xml:Higgs -> 4 muons" --event "groupF/event012.xml:Higgs -> 2 photons" \
    --event "groupF/event014.xml:Z -> 2 muons"

# 13 TeV ntuples: four-lepton events with a mass near the Higgs boson's
python3 atlas_ntuple2virtue.py data_*.4lep.root --m4l 115:135 --max-events 10 \
    --title "ATLAS Open Data 13 TeV: four-lepton events near 125 GeV" --out ATLAS_13TeV_4lep_Higgs_region.vworld.json
```

These commands produced the files in `examples/`. `atlas_jive2virtue.py` accepts two more options: `--pt-min` (default 1 GeV) and `--max-tracks` both reduce the number of tracks if playback lags. Both scripts take `--source`, the data credit written to the header as `"info": {"source": ...}`. Keep `vworld.py` in the same folder as the scripts.

## How the conversion works

Everything in this section follows VIRTUE's 4.0.0 world-file format, as revised on 2026-12-28. A copy of the format is in the user guide.

- **Model.** The header's `include` brings in the ATLAS model with the alias `ATLAS`. A converter for another detector names that detector's model file instead.
- **Frame and units.** Positions are in the ATLAS frame. The file's units, given in the library's defaults entry without a type or tags, are mm, ns, GeV and radians. The library also defines `C`, the speed of light in these units (299.792458 mm/ns), since VIRTUE has no built-in value. x points toward the center of the LHC and y points upward. VIRTUE mirrors x when it displays the file, as it does for the model.
- **Tracks and field.** Each charged track is a curve whose position is a helix formula of time. The formula is defined once in the file's library (`hx()`, `hy()`, `hz()`). A track's own `functions` give, as named values, its start point, direction and curvature `hk`, which is 0.2998 B q/p per meter for the 2 T solenoid. Tracks with no curvature are straight lines. The field direction (`hbx`, `hby`, `hbz`) is `[0, 0, -1]`; in VIRTUE's mirrored display, this reproduces the curvature that ATLAS measures.
- **Where tracks stop.** A track grows from its start point while t runs through its `"time": [start, end]`, so its end time stops it in the right place:
  - inner-detector tracks stop at the transition radiation tracker (TRT), r = 1.08 m and |z| = 2.72 m; the scripts compute this point with the same helix VIRTUE uses;
  - muons continue as straight segments through the calorimeters and the muon spectrometer.
- **Muons beyond the inner detector.** The toroid magnets bend muons in the R–z plane, which the solenoid helix can't reproduce. The JiveXML converter therefore follows the measured muon trajectory point by point. The ntuples contain no trajectory, so `atlas_ntuple2virtue.py` draws each muon straight out from the point where it leaves the inner detector.
- **Colors:**
  - **Tracks:** muons orange, electrons green, photons yellow. Other tracks are colored by momentum on VIRTUE's blue-to-red scale.
  - **Calorimeter towers and deposits:** bars pointing away from the collision point, colored on a log scale of transverse energy. Each event's `color_bar` range gives the scale.
  - **Jets:** translucent blue cones (tubes whose profile widens with the jet radius).
  - **Missing transverse energy:** a white line.
- **Event text.** Each event's `text.body` gives the candidate, its mass and the run and event numbers.
- **Beams.** The file's event defaults add the two incoming proton bunches, which meet at the collision point at t = 0.

## Proton beam energy scan

`proton_beam_scan.py` writes `Proton_beam_scan.vworld.json`, a VIRTUE 4.0.0 world file with two looping events, a polarized and an unpolarized proton. These are the beam-scan events in VIRTUE Lite's "Inside Protons and Nuclei". Over one loop, the energy of an electron hitting the proton rises from 0 to the top of the EIC's reach and falls back:

- At low energy the probe sees a point charge, a small, sharp white glow. As elastic scattering resolves the proton, the glow grows to the proton's 0.84 fm radius. Its brightness is the share of collisions that are not scatterings off partons.
- Above the pion threshold, partons appear: first the three valence quarks, then a sea of quarks, antiquarks and gluons at ever smaller momentum fraction x. At the top, the gluons fill the proton, the onset of saturation.
- Each parton is drawn when the current energy can resolve it. Its size is its transverse extent 2ħc/k_T, its edge softness encodes x, and its lifetime is its light-front lifetime, compressed for display.
- In the polarized event each parton carries a spin arrow. The arrow is measured along a random axis and biased toward the proton's spin (+y) by the helicity fit, scaled by how well the fit constrains it there.

**Getting the data.** The parton densities are LHAPDF grid sets from [lhapdfsets.web.cern.ch](https://lhapdfsets.web.cern.ch/current/). Unpack them into one folder:
```
for s in CT18NNLO JR14NNLO08VF NNPDFpol11_100; do curl -LO https://lhapdfsets.web.cern.ch/current/$s.tar.gz && tar xzf $s.tar.gz; done
python3 proton_beam_scan.py --pdf-dir . --out Proton_beam_scan.vworld.json
```
The script takes about 10 seconds. `--which polarized` or `--which unpolarized` writes one event, and `--seed` changes the random draw.

**Updating the model.** Every input that measurements set is either an LHAPDF set or a constant in the script's `MODEL INPUTS` section, with its source:

| Input | Default | Option or constant |
|---|---|---|
| Unpolarized PDFs, Q² ≥ 4 GeV² | CT18NNLO | `--pdf` |
| Unpolarized PDFs, Q² below 1.69 GeV² (blended up to 4 GeV²) | JR14NNLO08VF | `--pdf-low` (`none`: `--pdf` alone) |
| Helicity PDFs; replicas give each combination's significance | NNPDFpol1.1 | `--pol` |
| Gluon saturation below the HERA small-x data edge | GBW model, HERA fit with charm | `GBW_X0`, `GBW_LAMBDA`, `GBW_SIGMA0_MB` |
| Intrinsic transverse momentum | MAPTMD24 | `MAP_TMD`, `TMD_G2` |
| Transverse positions | Diehl–Kroll (valence), H1 DVCS (sea), H1 J/ψ (gluons) | `DK_PROFILE`, `SEA_SLOPE`, `GLUON_ALPHAP` |
| Orbital motion | Hatta–Yoshida, Wandzura–Wilczek part, with Diehl–Kroll E | `DK_E` |
| Elastic form factors | dipole | `DIPOLE_L2`, `MU_P` |

When a new fit appears as an LHAPDF set, pass its name to `--pdf` or `--pol`. With the EIC's data, the small-x gluon, sea and helicity fits will tighten. The partons drawn below x ≈ 10⁻⁴ and their spins will change most.

