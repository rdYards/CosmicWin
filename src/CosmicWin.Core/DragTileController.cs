using CosmicWin.Core.Interop;
using CosmicWin.Layout;

namespace CosmicWin.Core;

/// <summary>
/// Drag-to-tile: while a tiled window is dragged, shows where it would land; on release,
/// puts it there. Dropping on the edge of a tile splits that tile on that side, dropping
/// in the middle stacks the two. Used for Super+drag (mouse hook), for ordinary title-bar
/// drags (move/size events) and for dragging the tabs of a stack.
/// </summary>
public sealed class DragTileController
{
    private readonly WorkspaceManager _workspaceManager;
    private readonly TilingEngine _tilingEngine;
    private readonly MonitorManager _monitorManager;
    private readonly DropPreviewOverlay _preview;

    public DragTileController(
        WorkspaceManager workspaceManager,
        TilingEngine tilingEngine,
        MonitorManager monitorManager,
        DropPreviewOverlay preview)
    {
        _workspaceManager = workspaceManager;
        _tilingEngine = tilingEngine;
        _monitorManager = monitorManager;
        _preview = preview;
    }

    /// <summary>Active workspace of the monitor containing a screen point.</summary>
    private Workspace? WorkspaceAt(int x, int y)
    {
        foreach (var mon in _monitorManager.Monitors)
        {
            var b = mon.Bounds;
            if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom)
                return _workspaceManager.GetActiveWorkspace(mon.Index);
        }
        return null;
    }

    private bool IsTiled(IntPtr hwnd, out Workspace? source)
    {
        source = _workspaceManager.FindWorkspaceForWindow(hwnd);
        return source != null && source.Layout.Contains(hwnd);
    }

    /// <summary>Update the preview for a drag currently at this screen point.</summary>
    public void Preview(IntPtr dragged, int x, int y)
    {
        try
        {
            if (!IsTiled(dragged, out _)) { _preview.Hide(); return; }

            var target = WorkspaceAt(x, y);
            if (target != null && _tilingEngine.PreviewDrop(target, x, y, dragged) is { } landing)
                _preview.Show(landing.Area, landing.Stacks ? PreviewKind.Stack : PreviewKind.Place);
            else
                _preview.Hide();
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error in drag preview", ex);
        }
    }

    public void Cancel() => _preview.Hide();

    /// <summary>A tab is dragged along its own strip: it takes the position under the pointer at once.</summary>
    public void MoveTab(IntPtr dragged, int index)
    {
        _preview.Hide();
        if (IsTiled(dragged, out var workspace)) _tilingEngine.MoveTab(workspace!, dragged, index);
    }

    /// <summary>
    /// Finish a drag at this screen point. The dragged window is placed where the preview
    /// showed; with nothing under the pointer it snaps back to its tile (or, on another
    /// monitor, joins that monitor's workspace).
    /// </summary>
    public void Commit(IntPtr dragged, int x, int y)
    {
        _preview.Hide();
        try
        {
            if (!IsTiled(dragged, out var source) || source == null) return;

            var target = WorkspaceAt(x, y) ?? source;

            if (target == source)
            {
                if (_tilingEngine.HitTest(source, x, y, dragged) is { } hit)
                    _tilingEngine.Drop(source, dragged, hit);
                _tilingEngine.TileWorkspace(source, animate: true);
                return;
            }

            // Another monitor: change the window's workspace, then place it.
            var landing = _tilingEngine.HitTest(target, x, y, dragged);
            _workspaceManager.MoveWindowToMonitor(dragged, target.MonitorIndex, fireRetile: false);
            _tilingEngine.SyncTree(source);

            if (target.TilingEnabled)
            {
                if (landing is { } spot) _tilingEngine.Drop(target, dragged, spot);
                _tilingEngine.SyncTree(target); // places it beside the focused window if nothing was hit
            }

            _tilingEngine.TileWorkspace(source, animate: true);
            _tilingEngine.TileWorkspace(target, animate: true);
            Logger.Instance.Debug($"Dragged window {dragged} to monitor {target.MonitorIndex}");
        }
        catch (Exception ex)
        {
            Logger.Instance.Error("Error finishing drag-to-tile", ex);
        }
    }
}
