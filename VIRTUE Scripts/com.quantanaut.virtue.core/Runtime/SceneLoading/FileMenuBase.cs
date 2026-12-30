using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

namespace VirtueCore.SceneLoading
{
    // The file controls in the settings menu (each edition's FileMenu), laid
    // out by default as Lite has them:
    //
    //          Settings Menu
    //   [ Select Tour ][ Select World ]
    //   [   Manual    ][   Controls   ]
    //   [    Reset    ][   Credits    ]
    //
    // Volume, Move Speed and Sensitivity in the controls window (CreditsView.
    // AddSliders); the version line in the credits' top bar.
    //
    // Select World and Select Tour are the only ways in: one file browser
    // (FileBrowser) in their subject folders (the one-tree layout,
    // SceneFiles), listing only worlds or only tours. A picked world opens;
    // a picked tour starts (through the tour menu's Start Tour, which stays
    // there, hidden, with its calls).
    //
    // The three lists stay where they are -- the static objects' and animated
    // objects' file dropdowns and the tour dropdown, all hidden -- so loading,
    // saving and listing work as before. Made in code, so the scene isn't
    // edited. The edition's menus (PauseMenu) and tours (TourMaker) are
    // reached through the hooks below.
    public abstract class FileMenuBase : MonoBehaviour
    {
        private sealed class FileList
        {
            public string caption;                // "Tour"
            public System.Func<FileBrowser.Source> source;   // (made in the lists' Start)
        }

        private readonly List<FileList> lists = new List<FileList>();
        private readonly List<(FileList list, int index)> entries = new List<(FileList, int)>();
        private FileBrowser.Source browser;
        private bool browsingTours;               // the browser lists tours (Select Tour), else worlds
        protected string lastFolder;              // the folder of the file picked last
        protected ComponentMakerBase models;
        protected EventLoaderBase events;
        protected RectTransform settings;         // the settings menu
        protected RectTransform tourMenu;         // the tour menu (not shown)
        protected RectTransform startTour;        // its Start Tour button

        // ---- Hooks: what only the edition has ----

        // The tour list (TourMaker).
        protected abstract TMP_Dropdown TourDropdown { get; }
        protected abstract FileBrowser.Source TourSource { get; }

        // The pause menus (PauseMenu).
        protected abstract GameObject SettingsMenu { get; }
        protected abstract GameObject NavigationMenu { get; }
        protected abstract GameObject ControlsWindow { get; }
        protected abstract GameObject CreditsWindow { get; }
        protected abstract void RemoveNavButton(GameObject button);
        // The settings menu laid out again once the file controls are in it.
        protected virtual void RearrangeSettings(RectTransform topLeft) { }

        // Laid out in Awake (before any Start, e.g. where PauseMenu.Start
        // records the menus) rather than a frame after Start.
        protected virtual bool LaysOutBeforeStart => false;
        // The model and event menus' list rows closed up here (an edition
        // whose menus close them up themselves says no).
        protected virtual bool ClosesUpListRows => true;
        // More for the browser (e.g. adding files), once it is made.
        protected virtual void ConfigureBrowser(FileBrowser.Source source) { }
        // A frame after Start, once the lists are made.
        protected virtual void OnListsMade() { }

        // Select World and Select Tour: copies of `like` (a settings button)
        // without its calls, named and lettered so, opening the browser.
        protected Button[] SelectButtons(GameObject like)
        {
            var made = new Button[2];
            for (int k = 0; k < 2; k++)
            {
                bool tours = k == 1;
                string caption = tours ? "Select Tour" : "Select World";
                var b = Instantiate(like, settings, false).GetComponent<Button>();
                b.name = caption;
                for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
                    b.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
                b.onClick.RemoveAllListeners();
                if (tours) b.onClick.AddListener(OpenTours); else b.onClick.AddListener(OpenWorlds);
                b.gameObject.SetActive(true);
                Text t = b.GetComponentInChildren<Text>(true);
                if (t != null) t.text = caption;
                made[k] = b;
            }
            return made;
        }

        // ---- Setup ----

        protected virtual void Awake()
        {
            models = FindAnyObjectByType<ComponentMakerBase>(FindObjectsInactive.Include);
            events = FindAnyObjectByType<EventLoaderBase>(FindObjectsInactive.Include);
            TMP_Dropdown tourDropdown = TourDropdown;
            tourMenu = tourDropdown != null ? tourDropdown.transform.parent as RectTransform : null;
            startTour = tourMenu != null ? tourMenu.Find("Start Tour") as RectTransform : null;
            GameObject menu = SettingsMenu;
            settings = menu != null ? menu.transform as RectTransform : null;
            if (models == null || events == null || tourMenu == null || startTour == null || settings == null) return;

            lists.Add(new FileList { caption = "Model", source = () => models.BrowserSource });
            lists.Add(new FileList { caption = "Event", source = () => events.BrowserSource });
            lists.Add(new FileList { caption = "Tour", source = () => TourSource });

            if (LaysOutBeforeStart && !LayOutMenu()) lists.Clear();
        }

        protected virtual IEnumerator Start()
        {
            yield return null;   // after every Start: the lists, browsers and menu layouts are made
            if (lists.Count == 0) yield break;
            OnListsMade();
            foreach (FileList l in lists) if (l.source() == null) yield break;

            if (ClosesUpListRows)
            {
                CloseUpRow(models.fileDropdown);
                CloseUpRow(events.fileDropdown);
            }
            browser = new FileBrowser.Source
            {
                title = "Files",
                style = startTour.GetComponent<Button>(),
                panel = tourMenu.Find("Panel")?.GetComponent<Graphic>(),
                titleColour = tourMenu.Find("Menu Text")?.GetComponent<Text>(),
                count = () => { ListEntries(); return entries.Count; },
                path = Path,
                isUser = i => From(i, (s, j) => s.isUser != null && s.isUser(j)),
                isSelected = IsSelected,
                kind = i => i >= 0 && i < entries.Count ? (entries[i].list == lists[2] ? "tour" : "scene") : null,
                pick = Pick,
            };
            ConfigureBrowser(browser);

            if (!LaysOutBeforeStart) LayOutMenu();
        }

        // ---- The settings menu (Lite's layout; an edition may lay it out
        // its own way) ----
        protected virtual bool LayOutMenu()
        {
            RectTransform manual = ButtonCalled(settings, "Manual"), reset = ButtonCalled(settings, "Reset");
            RectTransform controls = ButtonCalled(settings, "Controls"), credits = ButtonCalled(settings, "Credits");
            if (manual == null || reset == null || controls == null || credits == null) return false;
            float row = manual.anchoredPosition.y - controls.anchoredPosition.y;
            if (row <= 1f) row = 30f;
            float bottom = controls.anchoredPosition.y - row;   // the scene's bottom row (Fullscreen's, in the camera menu)
            Text style = manual.GetComponentInChildren<Text>(true);
            Slider volume = settings.Find("Audio Slider")?.GetComponent<Slider>();
            Slider speed = settings.Find("Speed")?.GetComponent<Slider>();
            Slider sensitivity = settings.Find("Sensitivity")?.GetComponent<Slider>();

            // Select Tour and Select World, as Manual (without its calls).
            Button[] select = SelectButtons(manual.gameObject);
            RectTransform tourButton = (RectTransform)select[1].transform, worldButton = (RectTransform)select[0].transform;
            Cell(tourButton, manual, manual.anchoredPosition, style);
            Cell(worldButton, manual, manual.anchoredPosition, style);

            // Two columns, as the event menu's: its cells' width and the gap
            // between them (else as wide as the longest caption, with the
            // scene's gap), the right column's right edge where the scene
            // has it. From the bottom row up:
            //   [Reset] [Credits]
            //   [Manual] [Controls]
            //   [Select Tour] [Select World]
            // with the title above, the menu no taller than that, its bottom
            // level with the navigation menu's (SettingsMenuLayout).
            float width = CellWidth(style, reset.sizeDelta.x);
            float gap = (reset.anchoredPosition.x - reset.pivot.x * reset.sizeDelta.x)
                      - (manual.anchoredPosition.x + (1f - manual.pivot.x) * manual.sizeDelta.x);
            if (EventMenuCells(out float eventWidth, out float eventGap))
            {
                width = Mathf.Max(width, eventWidth);
                gap = eventGap;
            }
            if (gap <= 0f) gap = 4f;
            float rightEdge = reset.anchoredPosition.x + (1f - reset.pivot.x) * reset.sizeDelta.x;
            float Column(int i) => rightEdge - (1 - i) * (width + gap) - width * 0.5f;   // centers, left to right
            void Put(RectTransform rt, int column, int fromBottom)
            {
                rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
                rt.anchoredPosition = new Vector2(Column(column) + (rt.pivot.x - 0.5f) * width, bottom + fromBottom * row);
            }
            Put(tourButton, 0, 2); Put(worldButton, 1, 2);
            Put(manual, 0, 1); Put(controls, 1, 1);
            Put(reset, 0, 0); Put(credits, 1, 0);

            // Volume (Desktop's music), Speed and Sensitivity into the
            // controls window: the menu has no row left for them.
            var moved = new List<Slider>();
            foreach (Slider sl in new[] { volume, speed, sensitivity }) if (sl != null) moved.Add(sl);
            CreditsView.AddSliders(ControlsWindow, moved.ToArray());
            // The version line into the credits.
            if (settings.Find("Version") is Transform version)
            {
                Text v = version.GetComponent<Text>();
                if (v != null) CreditsView.AddVersion(CreditsWindow, v.text);
                version.gameObject.SetActive(false);
            }

            // The navigation menu's Tour Menu button goes; then the menu is laid
            // out again (as tall as the navigation menu now is).
            GameObject nav = NavigationMenu;
            if (nav != null)
                foreach (Button b in nav.GetComponentsInChildren<Button>(true))
                {
                    Text t = b.GetComponentInChildren<Text>(true);
                    if (t != null && t.text != null && t.text.Trim() == "Tour Menu") { RemoveNavButton(b.gameObject); break; }
                }
            RearrangeSettings(null);
            return true;
        }

        // The event menu's cell width and the gap between its two columns
        // (its Replay and Pause buttons, side by side), for the settings
        // menu's grid. False if it isn't found.
        private bool EventMenuCells(out float cellWidth, out float cellGap)
        {
            cellWidth = cellGap = 0f;
            if (settings == null || settings.parent == null) return false;
            foreach (Transform m in settings.parent)
            {
                if (m == settings || !(m is RectTransform menu)) continue;
                RectTransform replay = ButtonCalled(menu, "Replay"), pause = ButtonCalled(menu, "Pause");
                if (replay == null || pause == null || Mathf.Abs(replay.anchoredPosition.y - pause.anchoredPosition.y) > 1f) continue;
                if (Mathf.Abs(menu.localScale.x - settings.localScale.x) > 0.001f) return false;
                cellWidth = replay.sizeDelta.x;
                cellGap = Mathf.Abs(pause.anchoredPosition.x - replay.anchoredPosition.x) - cellWidth;
                return cellWidth > 1f;
            }
            return false;
        }
        protected static RectTransform ButtonCalled(RectTransform menu, string caption)
        {
            foreach (Button b in menu.GetComponentsInChildren<Button>(true))
            {
                if (b.transform.parent != menu) continue;
                Text t = b.GetComponentInChildren<Text>(true);
                if (t != null && t.text != null && t.text.Trim() == caption) return (RectTransform)b.transform;
            }
            return null;
        }

        // In a cell of the grid, the size and anchoring of `like`.
        protected static void Cell(RectTransform rt, RectTransform like, Vector2 place, Text style)
        {
            rt.anchorMin = like.anchorMin;
            rt.anchorMax = like.anchorMax;
            rt.pivot = like.pivot;
            rt.sizeDelta = like.sizeDelta;
            rt.localScale = like.localScale;
            rt.anchoredPosition = place;
            Text t = rt.GetComponentInChildren<Text>(true);
            if (t != null && style != null) { t.font = style.font; t.fontSize = style.fontSize; }
        }

        // A copy of a settings button (without its calls), in `column`'s column.
        protected Button Copy(RectTransform from, string caption, RectTransform column, float y, Text style)
        {
            var b = Instantiate(from.gameObject, settings, false).GetComponent<Button>();
            b.name = caption;
            for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
                b.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
            b.onClick.RemoveAllListeners();
            Cell((RectTransform)b.transform, column, new Vector2(column.anchoredPosition.x, y), style);
            Text t = b.GetComponentInChildren<Text>(true);
            if (t != null) t.text = caption;
            return b;
        }

        // The grid's columns: as wide as the longest caption, at least `least`.
        private static readonly string[] Captions = { "Select Tour", "Select World", "Manual", "Reset", "Controls", "Credits" };
        private const float CaptionPadding = 10f;

        private static float CellWidth(Text style, float least)
        {
            float need = least;
            if (style == null) return need;
            var generation = style.GetGenerationSettings(Vector2.zero);
            foreach (string c in Captions)
                need = Mathf.Max(need, style.cachedTextGeneratorForLayout.GetPreferredWidth(c, generation) / style.pixelsPerUnit
                                       + 2f * CaptionPadding);
            return Mathf.Ceil(need);
        }

        // ---- The browser ----
        // (protected, so DevClicks "FileMenu.OpenWorlds()" finds them)
        protected void OpenWorlds() => OpenBrowser(false);
        protected void OpenTours() => OpenBrowser(true);
        private string lastTourFolder;            // the folder of the tour picked last

        private void OpenBrowser(bool tours)
        {
            if (browser == null) return;
            browsingTours = tours;
            browser.title = tours ? "Tours" : "Worlds";
            FileBrowser.Open(browser, (tours ? lastTourFolder : lastFolder) ?? "");
        }
        // The browsed list's entries, afresh (files may be added and removed):
        // the tours, or the worlds. The event list is left out: it has the
        // same world files as the model list, and Pick sends those with
        // events there.
        private void ListEntries()
        {
            entries.Clear();
            foreach (FileList l in lists)
            {
                if (l == lists[1] || (l == lists[2]) != browsingTours) continue;
                FileBrowser.Source s = l.source();
                int n = s != null && s.dropdown != null ? s.dropdown.options.Count : 0;
                for (int i = 0; i < n; i++) entries.Add((l, i));
            }
        }

        private T From<T>(int i, System.Func<FileBrowser.Source, int, T> ask) =>
            i >= 0 && i < entries.Count ? ask(entries[i].list.source(), entries[i].index) : default;

        // "Particle Physics/BNL/EIC/ePIC"
        private string Path(int i)
        {
            if (i < 0 || i >= entries.Count) return "";
            var (l, j) = entries[i];
            FileBrowser.Source s = l.source();
            string p = s.path != null ? s.path(j) : null;
            if (string.IsNullOrEmpty(p)) p = s.dropdown.options[j].text ?? "";
            return p;
        }

        // The event list's entry for the same file as model list entry j (by
        // full path: labels can repeat), or -1.
        protected int EventIndexOf(int j)
        {
            string full = models.FullPathOf(j);
            TMP_Dropdown e = events.BrowserSource?.dropdown;
            if (full == null || e == null) return -1;
            for (int k = 0; k < e.options.Count; k++)
                if (string.Equals(events.FullPathOf(k), full, System.StringComparison.OrdinalIgnoreCase)) return k;
            return -1;
        }

        protected bool IsSelected(int i)
        {
            if (i < 0 || i >= entries.Count) return false;
            var (l, j) = entries[i];
            FileBrowser.Source s = l.source();
            if (s.dropdown != null && s.dropdown.value == j) return true;
            if (l != lists[0]) return false;
            int k = EventIndexOf(j);
            return k >= 0 && events.BrowserSource.dropdown.value == k;
        }

        // A tour is selected and starts at once (the tour menu's Start Tour,
        // with its calls). A world, as from the list's own browser: the
        // selected file again reloads it; another is selected, and it loads.
        // One world at a time: a world file with events goes to the event
        // list (which loads its static objects too); any other to the model
        // list, after the previous world's animated objects are cleared (its
        // own, if any, then load with it).
        private void Pick(int i)
        {
            if (i < 0 || i >= entries.Count) return;
            var (l, j) = entries[i];
            string p = Path(i);
            int slash = p.LastIndexOf('/');
            string folder = slash > 0 ? p.Substring(0, slash) : "";
            if (l == lists[2])
            {
                lastTourFolder = folder;
                TMP_Dropdown tours = l.source().dropdown;
                tours.value = j;
                tours.RefreshShownValue();
                startTour.GetComponent<Button>()?.onClick.Invoke();
                return;
            }
            lastFolder = folder;
            if (l == lists[0])
            {
                string full = models.FullPathOf(j);
                int k = full != null && SceneFiles.HasEvents(full) ? EventIndexOf(j) : -1;
                if (k >= 0) { l = lists[1]; j = k; }
                else events.ClearEventFile();
            }
            FileBrowser.Source s = l.source();
            if (s.dropdown.value == j) s.reselected?.Invoke(j);
            else s.dropdown.value = j;
        }

        // The browser's Remove: an added file off its own list.
        protected void RemoveUserEntry(int i)
        {
            if (i >= 0 && i < entries.Count) entries[i].list.source().removeUser?.Invoke(entries[i].index);
        }

#if VIRTUE_DEV
        // For checks (DevClicks "FileMenu.PickNamed=Scenes|Rose Galaxy"):
        // picks the first file of that name, as the browser would ("Tours|..."
        // a tour, which then starts; any other folder text a world file).
        public void PickNamed(string spec)
        {
            int bar = spec.IndexOf('|');
            if (bar < 0 || browser == null) return;
            string folder = spec.Substring(0, bar), name = spec.Substring(bar + 1);
            FileBrowser.TryClose();   // (a pick closes the browser)
            browsingTours = folder == "Tours";
            ListEntries();
            for (int i = 0; i < entries.Count; i++)
            {
                string p = Path(i);
                if ((entries[i].list == lists[2]) == (folder == "Tours") && p.Substring(p.LastIndexOf('/') + 1) == name) { Pick(i); return; }
            }
            Debug.LogWarning("FileMenu: no " + spec);
        }
#endif

        // ---- The model and event menus ----
        // The file dropdown hidden and its row closed up: what was above it moves
        // down a row, and the menu (growing up from its bottom edge) loses a row.
        protected static void CloseUpRow(TMP_Dropdown dropdown)
        {
            if (dropdown == null) return;
            var rt = (RectTransform)dropdown.transform;
            var parent = rt.parent as RectTransform;
            if (parent == null) return;
            float row = rt.sizeDelta.y, y = rt.anchoredPosition.y;
            dropdown.gameObject.SetActive(false);
            // (a row the dropdown shares with a button stays: only the dropdown goes)
            foreach (RectTransform child in parent)
                if (child != rt && child.gameObject.activeSelf && child.anchorMin.y == child.anchorMax.y
                    && Mathf.Abs(child.anchoredPosition.y - y) < row * 0.5f)
                    return;
            foreach (RectTransform child in parent)
            {
                if (child == rt || child.anchorMin.y != child.anchorMax.y) continue;   // (the stretched panel)
                if (child.anchoredPosition.y > y + 1f)
                    child.anchoredPosition -= new Vector2(0f, row);
            }
            parent.sizeDelta -= new Vector2(0f, row);
        }
    }
}
