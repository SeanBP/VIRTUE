using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;
using VirtueCore.Models;

#pragma warning disable 0618

// The 1 and 5 unit grids, in the loaded model file's length unit and at its
// scale (ModelScale): a model in metres gets the 1 m and 5 m grids, one in au
// a 1 au and a 5 au grid. The lines are kept in grid units and placed (and
// sized) again whenever the model's scale changes.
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

    private bool isOneMeterGridActive = false;
    private bool isFiveMeterGridActive = false;
    private bool toggleGrid = true;

    private float renderDistance = 0f;   // grid units

    // Parent of the grid lines, at the data-space origin: it follows the
    // floating origin (WorldOrigin), and the lines are in its local space.
    private Transform gridRoot;

    void Start()
    {
        gridRoot = WorldOrigin.CreateRoot("Grid");
        // Create both grids and set initial states
        oneMeterGrid = CreateGrid(1f, 5);
        fiveMeterGrid = CreateGrid(5f, 15);
        foreach (UnityEngine.UI.Text caption in new[] { OmText, FmText, lineRenderText })
            if (caption != null) fullSize[caption] = caption.fontSize;
        ModelScale.Changed += Rescale;
        Rescale();

        SetGridActive(oneMeterGrid, false);
        SetGridActive(fiveMeterGrid, false);

        RestoreSettings();
    }

    void OnDestroy() => ModelScale.Changed -= Rescale;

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
        if (toggleGrid)
        {
            // Render the grid lines based on render distance
            if (isOneMeterGridActive) UpdateGridVisibility(oneMeterGrid);
            if (isFiveMeterGridActive) UpdateGridVisibility(fiveMeterGrid);
        }
    }

    public void RenderAll()
    {
        toggleGrid = !toggleGrid;
        lineRenderText.text = toggleGrid ? "Show Full Grid" : "Show Local Grid";
        FitCaptions();

        if (!toggleGrid & isOneMeterGridActive)
            SetGridVisibility(oneMeterGrid, true);
        if (!toggleGrid & isFiveMeterGridActive)
            SetGridVisibility(fiveMeterGrid, true);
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
            renderDistance = 1f;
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
            renderDistance = 5f;
        }
        UpdateCaptions();
    }

    private void UpdateCaptions()
    {
        if (OmText != null) OmText.text = ModelScale.GridCaption(isOneMeterGridActive, 1);
        if (FmText != null) FmText.text = ModelScale.GridCaption(isFiveMeterGridActive, 5);
        FitCaptions();
    }

    // The three grid buttons' captions share one size: the buttons' usual
    // size, or, when one is too long for its button at that size (a longer
    // unit: "Show 5 Mpc Grid"), the largest at which all three fit with a
    // margin at each side.
    private readonly Dictionary<UnityEngine.UI.Text, int> fullSize = new Dictionary<UnityEngine.UI.Text, int>();
    private const float CaptionMargin = 0.05f;   // of the button's width, each side

    private void FitCaptions()
    {
        float shrink = 1f;
        foreach (var kv in fullSize)
        {
            UnityEngine.UI.Text caption = kv.Key;
            if (caption == null) continue;
            caption.fontSize = kv.Value;
            float room = caption.rectTransform.rect.width * (1f - 2f * CaptionMargin);
            float width = caption.preferredWidth;
            if (room > 0f && width > room) shrink = Mathf.Min(shrink, room / width);
        }
        foreach (var kv in fullSize)
            if (kv.Key != null) kv.Key.fontSize = Mathf.Max(1, Mathf.FloorToInt(kv.Value * shrink));
    }

    // The lines placed and sized for the model's scale, and the captions
    // named for its unit.
    private void Rescale()
    {
        float k = ModelScale.PerUnit;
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

        float thinLine = 0.01f;
        float thickLine = 0.04f;

        Material whiteDiffuseMat = new Material(Shader.Find("Sprites/Default"));

        for (float i = -length; i <= length; i += spacing)
        {
            for (float j = -length; j <= length; j += spacing)
            {
                grid.Add(CreateLine(new Vector3(j, -length, i), new Vector3(j, length, i), thinLine, thickLine, whiteDiffuseMat));
                grid.Add(CreateLine(new Vector3(-length, j, i), new Vector3(length, j, i), thinLine, thickLine, whiteDiffuseMat));
                grid.Add(CreateLine(new Vector3(j, i, -length), new Vector3(j, i, length), thinLine, thickLine, whiteDiffuseMat));
            }
        }

        return grid;
    }

    private GridLine CreateLine(Vector3 start, Vector3 end, float thinLine, float thickLine, Material material)
    {
        GameObject line = new GameObject("GridLine");

        LineRenderer lr = line.AddComponent<LineRenderer>();
        lr.material = material;
        lr.positionCount = 2;

        float thickness = (Mathf.Abs(start.x) % 5 == 0 && Mathf.Abs(start.z) % 5 == 0) ? thickLine : thinLine;

        lr.startColor = Color.white;
        lr.endColor = Color.white;
        lr.useWorldSpace = false;
        line.transform.SetParent(gridRoot, false);

        return new GridLine { renderer = lr, start = start, end = end, width = thickness };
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
            line.renderer.enabled = isVisible;
    }

    private void UpdateGridVisibility(List<GridLine> grid)
    {
        // The viewer's place in grid units (data space over the scale).
        Vector3 eye = WorldOrigin.ToWorld(lookAhead.position) / ModelScale.PerUnit;
        foreach (GridLine line in grid)
        {
            Vector3 startPoint = line.start;
            Vector3 endPoint = line.end;

            bool withinDistance = false;

            if (startPoint.x == -endPoint.x && endPoint.x != 0)
            {
                withinDistance = Math.Abs(eye.y - startPoint.y) <= renderDistance &&
                                 Math.Abs(eye.z - startPoint.z) <= renderDistance;
            }
            else if (startPoint.y == -endPoint.y && endPoint.y != 0)
            {
                withinDistance = Math.Abs(eye.x - startPoint.x) <= renderDistance &&
                                 Math.Abs(eye.z - startPoint.z) <= renderDistance;
            }
            else if (startPoint.z == -endPoint.z && endPoint.z != 0)
            {
                withinDistance = Math.Abs(eye.y - startPoint.y) <= renderDistance &&
                                 Math.Abs(eye.x - startPoint.x) <= renderDistance;
            }

            line.renderer.enabled = withinDistance;
        }
    }
}
