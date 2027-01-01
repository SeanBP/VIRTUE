using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;
using VirtueCore.Models;

#pragma warning disable 0618

// The small and large grids, in the loaded model file's length unit and at
// its scale (ModelScale). The small grid's spacing is the round number of the
// file's units (1, 2 or 5 times a power of ten) nearest a metre as shown, and
// the large grid's five times that: a full-size model in metres gets the 1 m
// and 5 m grids, a galaxy at 10 cm per kpc a 10 kpc and a 50 kpc grid, so the
// grids fill about the same room whatever the unit. The lines are kept in
// grid units and placed (and sized) again whenever the model's scale changes;
// all are one width. One button steps through them: the small grid's local
// cell, the small grid in full, the large grid's local cell, the large grid
// in full, none. (The scene's other two grid buttons are hidden.) The local
// grid is the one cell of the shown grid in front of the viewer, a cube that
// moves cell to cell as they turn and move; the full grid draws every line.
public class GridMaker : MonoBehaviour
{
    public Transform lookAhead;
    public UnityEngine.UI.Text OmText;
    public UnityEngine.UI.Text FmText;
    public UnityEngine.UI.Text lineRenderText;

    private sealed class GridLine
    {
        public LineRenderer renderer;
        public Vector3 start, end;   // grid units
        public float width;          // grid units
    }

    private List<GridLine> oneMeterGrid;
    private List<GridLine> fiveMeterGrid;

    private const float LineWidth = 0.02f;   // grid units, every line

    // The local grid's cube: its 12 edges, as a unit cube's (0 to 1 on each
    // axis), placed at the cell around the viewer.
    private readonly List<GridLine> cube = new List<GridLine>();

    // The axes at the origin, one cell of the shown grid long, so the
    // right-handed frame reads at a glance: +x red, +y green, +z blue (in the
    // file's coordinates; Unity's x is the file's mirrored). Shown with either
    // grid, local or full, wider than the grid lines and drawn over them.
    private readonly List<GridLine> axes = new List<GridLine>();
    private static readonly Color[] AxisColors =
        { new Color(1f, 0.25f, 0.25f), new Color(0.25f, 1f, 0.25f), new Color(0.3f, 0.5f, 1f) };
    private static readonly Vector3[] AxisDirections = { Vector3.left, Vector3.up, Vector3.forward };
    private const float AxisWidth = 0.05f;   // grid units
    private Material axisMaterial;

    private bool isOneMeterGridActive = false;
    private bool isFiveMeterGridActive = false;
    private bool toggleGrid = true;

    private double cell = 1.0;            // file units per grid unit

    // Parent of the grid lines, at the data-space origin: it follows the
    // floating origin (WorldOrigin), and the lines are in its local space.
    private Transform gridRoot;

    void Start()
    {
        gridRoot = WorldOrigin.CreateRoot("Grid");
        // Create both grids and set initial states
        oneMeterGrid = CreateGrid(1f, 5);
        fiveMeterGrid = CreateGrid(5f, 15);
        CreateCube();
        CreateAxes();
        foreach (UnityEngine.UI.Text caption in new[] { OmText, lineRenderText })
            if (caption != null) fullSize[caption] = caption.fontSize;
        MergeButtons();
        ModelScale.Changed += Rescale;
        Rescale();

        SetGridActive(oneMeterGrid, false);
        SetGridActive(fiveMeterGrid, false);

        RestoreSettings();
    }

    void OnDestroy() => ModelScale.Changed -= Rescale;

    // The small grid's button steps through the grids; the large grid's and
    // the full/local one go.
    private void MergeButtons()
    {
        Button one = OmText != null ? OmText.GetComponentInParent<Button>(true) : null;
        if (one != null)
        {
            for (int i = 0; i < one.onClick.GetPersistentEventCount(); i++)
                one.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
            one.onClick.AddListener(CycleGrid);
        }
        Button five = FmText != null ? FmText.GetComponentInParent<Button>(true) : null;
        if (five != null && five != one) five.gameObject.SetActive(false);
        Button full = lineRenderText != null ? lineRenderText.GetComponentInParent<Button>(true) : null;
        if (full != null && full != one) full.gameObject.SetActive(false);
    }

    // Off -> small grid, local -> small grid, full -> large grid, local ->
    // large grid, full -> off.
    public void CycleGrid()
    {
        bool shown = isOneMeterGridActive || isFiveMeterGridActive;
        if (!shown) { SetFull(false); OneMGrid(); }
        else if (toggleGrid) SetFull(true);                               // the same grid, in full
        else if (isOneMeterGridActive) { SetFull(false); FiveMGrid(); }   // on to the large grid
        else { FiveMGrid(); SetFull(false); }                             // off
        UpdateCaptions();
    }

    private void SetFull(bool full)
    {
        if (toggleGrid == full) RenderAll();
    }

    // ---- Saved settings ----
    // Which grid is shown and whether it's drawn in full are remembered
    // between launches.
    private const string OneKey = "grid.oneMeter";
    private const string FiveKey = "grid.fiveMeter";
    private const string FullKey = "grid.full";

    private void RestoreSettings()
    {
        if (SavedSettings.GetBool(FullKey, false) && toggleGrid)
            RenderAll();
        if (SavedSettings.GetBool(FiveKey, false))
            FiveMGrid();
        else if (SavedSettings.GetBool(OneKey, false))
            OneMGrid();

        VirtueCore.Shared.SavedSettings.Register(this, () =>
        {
            SavedSettings.SetBool(OneKey, isOneMeterGridActive);
            SavedSettings.SetBool(FiveKey, isFiveMeterGridActive);
            SavedSettings.SetBool(FullKey, !toggleGrid);
        });
    }

    public void DeactivateGrids()
    {
        SetGridActive(oneMeterGrid, false);
        SetGridActive(fiveMeterGrid, false);
        isOneMeterGridActive = false;
        isFiveMeterGridActive = false;
        UpdateCaptions();
    }

    void Update()
    {
        bool local = toggleGrid && (isOneMeterGridActive || isFiveMeterGridActive);
        SetGridVisibility(cube, local);
        if (local) PlaceCube();
        bool shown = isOneMeterGridActive || isFiveMeterGridActive;
        SetGridVisibility(axes, shown);
        if (shown) PlaceAxes();
    }

    public void RenderAll()
    {
        toggleGrid = !toggleGrid;
        if (lineRenderText != null) lineRenderText.text = toggleGrid ? "Show Full Grid" : "Show Local Grid";
        FitCaptions();

        // full: the shown grid's every line; local: only the cube (Update)
        SetGridVisibility(oneMeterGrid, !toggleGrid && isOneMeterGridActive);
        SetGridVisibility(fiveMeterGrid, !toggleGrid && isFiveMeterGridActive);
    }

    public void OneMGrid()
    {
        if (isOneMeterGridActive)
        {
            SetGridActive(oneMeterGrid, false);
        }
        else
        {
            SetGridActive(fiveMeterGrid, false);
            SetGridActive(oneMeterGrid, true);
        }
        UpdateCaptions();
    }

    public void FiveMGrid()
    {
        if (isFiveMeterGridActive)
        {
            SetGridActive(fiveMeterGrid, false);
        }
        else
        {
            SetGridActive(oneMeterGrid, false);
            SetGridActive(fiveMeterGrid, true);
        }
        UpdateCaptions();
    }

    private void UpdateCaptions()
    {
        // The one button says what it does next.
        if (OmText != null)
        {
            bool shown = isOneMeterGridActive || isFiveMeterGridActive;
            if (!shown) OmText.text = ModelScale.GridCaption(false, cell);
            else if (toggleGrid) OmText.text = FullCaption(isFiveMeterGridActive ? 5 * cell : cell);
            else if (isOneMeterGridActive) OmText.text = ModelScale.GridCaption(false, 5 * cell);
            else OmText.text = "Hide Grid";
        }
        if (FmText != null) FmText.text = ModelScale.GridCaption(isFiveMeterGridActive, 5 * cell);
        FitCaptions();
    }

    // "Full 1m Grid": the shown grid's next step, every line of it.
    private static string FullCaption(double spacing) =>
        "Full " + ModelScale.GridCaption(false, spacing).Substring("Show ".Length);

    // Each grid button's caption at the buttons' usual size, or, when it is
    // too long for its button at that size (a longer unit: "Show 5 Mpc
    // Grid"), the largest at which it fits with a margin at each side. Each
    // button's on its own: one long caption doesn't shrink the other.
    private readonly Dictionary<UnityEngine.UI.Text, int> fullSize = new Dictionary<UnityEngine.UI.Text, int>();
    private const float CaptionMargin = 0.05f;   // of the button's width, each side

    private void FitCaptions()
    {
        foreach (var kv in fullSize)
        {
            UnityEngine.UI.Text caption = kv.Key;
            if (caption == null) continue;
            caption.fontSize = kv.Value;
            // The margin is the button's: VR's caption boxes are wider than
            // their buttons, so the caption's own width isn't the room.
            float width0 = caption.rectTransform.rect.width;
            if (caption.rectTransform.parent is RectTransform button && caption.rectTransform.localScale.x > 0f)
                width0 = Mathf.Min(width0, button.rect.width / caption.rectTransform.localScale.x);
            float room = width0 * (1f - 2f * CaptionMargin);
            float width = caption.preferredWidth;
            if (room > 0f && width > room)
                caption.fontSize = Mathf.Max(1, Mathf.FloorToInt(kv.Value * room / width));
        }
    }

    // The lines placed and sized for the model's scale, and the captions
    // named for its unit.
    private void Rescale()
    {
        cell = ModelScale.RoundUnits(1f);
        float k = (float)(ModelScale.PerUnit * cell);
        foreach (List<GridLine> grid in new[] { oneMeterGrid, fiveMeterGrid })
        {
            if (grid == null) continue;
            foreach (GridLine line in grid)
            {
                line.renderer.SetPosition(0, line.start * k);
                line.renderer.SetPosition(1, line.end * k);
                line.renderer.startWidth = line.renderer.endWidth = line.width * k;
            }
        }
        UpdateCaptions();
    }

    private List<GridLine> CreateGrid(float spacing, int length)
    {
        List<GridLine> grid = new List<GridLine>();

        for (float i = -length; i <= length; i += spacing)
        {
            for (float j = -length; j <= length; j += spacing)
            {
                grid.Add(CreateLine(new Vector3(j, -length, i), new Vector3(j, length, i)));
                grid.Add(CreateLine(new Vector3(-length, j, i), new Vector3(length, j, i)));
                grid.Add(CreateLine(new Vector3(j, i, -length), new Vector3(j, i, length)));
            }
        }

        return grid;
    }

    private void CreateCube()
    {
        // along x, y and z: the four edges at the other two axes' 0 and 1
        for (int axis = 0; axis < 3; axis++)
            for (int a = 0; a <= 1; a++)
                for (int b = 0; b <= 1; b++)
                {
                    Vector3 start = Vector3.zero;
                    start[(axis + 1) % 3] = a;
                    start[(axis + 2) % 3] = b;
                    Vector3 end = start;
                    end[axis] = 1f;
                    GridLine edge = CreateLine(start, end);
                    edge.renderer.enabled = false;
                    cube.Add(edge);
                }
    }

    // The cube at the shown grid's cell in front of the viewer: the one holding
    // the point two cells straight ahead, so it never holds the viewer (no
    // point of a cell is more than sqrt(3) cells from another).
    private void PlaceCube()
    {
        float s = isFiveMeterGridActive ? 5f : 1f;   // the cell, grid units
        float k = (float)(ModelScale.PerUnit * cell);
        Transform viewer = lookAhead.parent != null ? lookAhead.parent : lookAhead;
        Vector3 ahead = viewer.position + viewer.forward * (2f * s * k);
        Vector3 eye = WorldOrigin.ToWorld(ahead) / k;
        Vector3 corner = new Vector3(Mathf.Floor(eye.x / s), Mathf.Floor(eye.y / s), Mathf.Floor(eye.z / s)) * s;
        foreach (GridLine edge in cube)
        {
            edge.renderer.SetPosition(0, (corner + edge.start * s) * k);
            edge.renderer.SetPosition(1, (corner + edge.end * s) * k);
            edge.renderer.startWidth = edge.renderer.endWidth = edge.width * k;
        }
    }

    private void CreateAxes()
    {
        // (queued just after the grid lines, so an axis shows over the grid
        // line it lies on)
        axisMaterial = new Material(Shader.Find("Sprites/Default")) { renderQueue = 3001 };
        for (int i = 0; i < 3; i++)
        {
            GridLine axis = CreateLine(Vector3.zero, AxisDirections[i]);
            axis.renderer.name = "GridAxis";
            axis.renderer.material = axisMaterial;
            axis.renderer.startColor = axis.renderer.endColor = AxisColors[i];
            axis.width = AxisWidth;
            axis.renderer.enabled = false;
            axes.Add(axis);
        }
    }

    // The axes one cell of the shown grid long (the large grid's cell is 5).
    private void PlaceAxes()
    {
        float s = isFiveMeterGridActive ? 5f : 1f;
        float k = (float)(ModelScale.PerUnit * cell);
        foreach (GridLine axis in axes)
        {
            axis.renderer.SetPosition(0, Vector3.zero);
            axis.renderer.SetPosition(1, axis.end * s * k);
            axis.renderer.startWidth = axis.renderer.endWidth = axis.width * k;
        }
    }

    private Material lineMaterial;

    private GridLine CreateLine(Vector3 start, Vector3 end)
    {
        GameObject line = new GameObject("GridLine");

        LineRenderer lr = line.AddComponent<LineRenderer>();
        lr.material = lineMaterial ??= new Material(Shader.Find("Sprites/Default"));
        lr.positionCount = 2;

        lr.startColor = Color.white;
        lr.endColor = Color.white;
        lr.useWorldSpace = false;
        line.transform.SetParent(gridRoot, false);

        return new GridLine { renderer = lr, start = start, end = end, width = LineWidth };
    }

    private void SetGridActive(List<GridLine> grid, bool isActive)
    {
        if (grid == oneMeterGrid) isOneMeterGridActive = isActive;
        if (grid == fiveMeterGrid) isFiveMeterGridActive = isActive;

        if (!toggleGrid & isActive)
            SetGridVisibility(grid, isActive);
        if (!isActive)
            SetGridVisibility(grid, isActive);
    }

    private void SetGridVisibility(List<GridLine> grid, bool isVisible)
    {
        foreach (GridLine line in grid)
            if (line.renderer.enabled != isVisible) line.renderer.enabled = isVisible;
    }
}
