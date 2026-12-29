using SVMono.GameFixes;

namespace SVMono.Tests;

/// <summary>The camera can zoom out past Stardew's own 75% stop, and that zoom is kept like any other.</summary>
internal static class ZoomTests
{
    public static void Run(Action<bool, string> assert)
    {
        assert(MobileTouchController.MinZoom <= 0.50f && MobileTouchController.MinZoom > 0.3f,
            $"Zoom: the camera zooms out to {MobileTouchController.MinZoom:P0}");
        assert(MobileTouchController.EvaluateViewScaleDrift(1.00f, 1.00f, 0.50f, 1.00f, false, false, false, 3)
                == MobileTouchController.ViewScaleSyncAction.RestoreSaved,
            "Zoom: a far-out 50% zoom is restored if the game resets it (after sleeping or loading)");
        assert(MobileTouchController.EvaluateViewScaleDrift(0.50f, 1.00f, 0.50f, 1.00f, false, false, false, 3)
                == MobileTouchController.ViewScaleSyncAction.None,
            "Zoom: a 50% zoom that matches what was saved is left alone");
    }
}
