using System;
using System.Collections.Generic;
using Godot;
using STS2Mobile.Launcher.Components;
using STS2Mobile.Launcher.Sections;
using STS2Mobile.Steam;

namespace STS2Mobile.Launcher;

// Builds the launcher UI layout programmatically with a split panel:
// left side has login/download/action controls, right side has a console log.
public class LauncherView
{
    public LoginSection Login { get; }
    public CodeSection Code { get; }
    public DownloadSection Download { get; }
    public ActionSection Actions { get; }
    public ModManagerSection ModManager { get; }
    public StyledButton ModManagerButton { get; }
    public StyledButton ModsButton { get; }
    public LogView Log { get; }
    public StyledButton DebugButton { get; }

    private readonly StyledLabel _statusLabel;
    private readonly Control _parent;
    private readonly StyledPanel _panel;

    // Issue #38: the ctor hooks the root viewport's SizeChanged, and the root
    // viewport outlives LauncherUI (freed at the PLAY handoff). Keep the exact
    // delegate so DetachViewportHook can disconnect it — otherwise the stale
    // connection fires against the disposed LauncherUI on every fold/unfold/
    // rotate for the rest of the game session (ObjectDisposedException).
    private Viewport _hookedViewport;
    private Action _viewportSizeChangedHandler;

    // Exposed so the controller can use this Control as a parent when adding
    // overlays (e.g. CloudConflictDialog opened from the Save Manager button).
    public Control RootControl => _parent;

    public LauncherView(Control parent, float scale)
    {
        _parent = parent;
        _scale = scale;
        parent.SetAnchorsPreset(Control.LayoutPreset.FullRect);

        // The launcher UI otherwise inherits Godot's built-in Latin-only default
        // font, so CJK mod names (e.g. Workshop titles like "海克斯符文" or Japanese
        // mods) render as tofu boxes. Apply a SystemFont with OS fallback as the
        // theme's default font on the launcher root — on Android this resolves
        // through the system stack (Roboto → NotoSansCJK) and cascades to every
        // descendant Control (labels, buttons, line edits). Scoped to the launcher
        // tree, so the game's own theming is untouched.
        try
        {
            var sysFont = new SystemFont();
            sysFont.FontNames = new[] { "sans-serif" };
            sysFont.AllowSystemFallback = true;
            var theme = new Theme { DefaultFont = sysFont };
            parent.Theme = theme;
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[Launcher] Failed to set CJK-capable theme font: {ex.Message}");
        }

        var vpSize = parent.GetViewport()?.GetVisibleRect().Size ?? new Vector2(1920, 1080);

        var bg = new ScreenBackground();
        bg.GuiInput += DismissKeyboard;
        parent.AddChild(bg);

        _panel = new StyledPanel(scale, widthRatio: 0.95f, heightRatio: 0.92f);
        _panel.UpdateSizeFromViewport(vpSize);
        _panel.Panel.GuiInput += DismissKeyboard;
        parent.AddChild(_panel);

        // Widget scale stays fixed (Window ContentScale handles physical mapping),
        // but the logical visible rect extends along the wider axis under
        // ContentScaleAspect.Expand. Without recomputing the panel min-size, it
        // stays centered at its original 1824×994 logical with black bars on
        // any axis that grew (most visible after a foldable hinge transition).
        // The parent.Size update is essential — LauncherUI's parent in the
        // running game is `gameNode` (a Node, not a Control), so anchors don't
        // drive auto-sizing. Without setting Size, every child sees a stale
        // size from the previous viewport and the panel snaps to the corner.
        // (parent.Size update was present in v0.3.5, dropped in v0.3.6 along
        // with the hook itself, hook re-added in v0.3.6 but missing this line —
        // restored in v0.3.8.)
        var vp = parent.GetViewport();
        if (vp != null)
        {
            _hookedViewport = vp;
            _viewportSizeChangedHandler = () =>
            {
                // Wrapped: an exception thrown from a signal callback is swallowed
                // by the native emitter (only ExceptionUtils logs it, with the C#
                // frames elided) — device logs showed an unattributed NRE during
                // orientation flips. Log the full exception here to pinpoint it.
                try
                {
                    // Issue #38 second line of defense: if a teardown path ever
                    // skips DetachViewportHook (e.g. game-side removal where
                    // OnExitTree itself faulted), self-detach instead of hitting
                    // the disposed LauncherUI on every hinge/rotate event.
                    if (!GodotObject.IsInstanceValid(_parent))
                    {
                        DetachViewportHook();
                        return;
                    }
                    OnViewportSizeChanged();
                }
                catch (Exception ex)
                {
                    PatchHelper.Log($"[Launcher] Viewport SizeChanged handler failed: {ex}");
                }
            };
            vp.SizeChanged += _viewportSizeChangedHandler;
        }
        else
        {
            PatchHelper.Log("[Launcher] No viewport at construction; resize hook skipped");
        }

        var hbox = new HBoxContainer();
        hbox.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        hbox.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        hbox.AddThemeConstantOverride("separation", (int)(16 * scale));
        _panel.Content.AddChild(hbox);

        var leftCenter = new CenterContainer();
        leftCenter.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        leftCenter.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        leftCenter.SizeFlagsStretchRatio = 1f;
        hbox.AddChild(leftCenter);

        var left = new VBoxContainer();
        left.CustomMinimumSize = new Vector2((int)(200 * scale), 0);
        left.AddThemeConstantOverride("separation", (int)(10 * scale));
        leftCenter.AddChild(left);

        var title = new StyledLabel("StS2 Launcher", scale, fontSize: 26);
        left.AddChild(title);
        left.AddChild(new HSeparator());

        _statusLabel = new StyledLabel("Initializing...", scale);
        _statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        left.AddChild(_statusLabel);

        Login = new LoginSection(scale);
        left.AddChild(Login);

        Code = new CodeSection(scale);
        left.AddChild(Code);

        Download = new DownloadSection(scale);
        left.AddChild(Download);

        Actions = new ActionSection(scale);
        left.AddChild(Actions);

        // Issue #58: entry point to the full-screen Mod Hub (revived WIP flow).
        ModsButton = new StyledButton("MOD MANAGER", scale, fontSize: 14, height: 40);
        ModsButton.Visible = false;
        left.AddChild(ModsButton);

        // Repurposed in 0.3.0: opens the Save Sync dialog instead of the WIP
        // mod manager screen (that flow is now the Mod Hub, reachable via
        // ModsButton above since issue #58).
        ModManagerButton = new StyledButton("SAVE MANAGER", scale, fontSize: 14, height: 40);
        ModManagerButton.Visible = false;
        left.AddChild(ModManagerButton);

        // FMOD attribution (required by FMOD EULA).
        var fmodContainer = new VBoxContainer();
        fmodContainer.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        fmodContainer.Alignment = BoxContainer.AlignmentMode.End;
        left.AddChild(fmodContainer);

        var fmodLogo = LoadFmodLogo(scale);
        if (fmodLogo != null)
            fmodContainer.AddChild(fmodLogo);

        var fmodCredit = new StyledLabel(
            "Made using FMOD Studio by Firelight Technologies Pty Ltd.",
            scale,
            fontSize: 8
        );
        fmodCredit.AddThemeColorOverride("font_color", new Color(0.5f, 0.5f, 0.55f));
        fmodContainer.AddChild(fmodCredit);

        var right = new VBoxContainer();
        right.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        right.SizeFlagsStretchRatio = 1f;
        hbox.AddChild(right);

        var logHeader = new HBoxContainer();
        logHeader.AddThemeConstantOverride("separation", (int)(8 * scale));
        right.AddChild(logHeader);

        var logTitle = new StyledLabel("Console", scale, fontSize: 14);
        logTitle.AddThemeColorOverride("font_color", new Color(0.6f, 0.6f, 0.65f));
        logTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        logHeader.AddChild(logTitle);

        DebugButton = new StyledButton("Debug: OFF", scale, fontSize: 11, height: 28);
        DebugButton.CustomMinimumSize = new Vector2(
            (int)(110 * scale),
            DebugButton.CustomMinimumSize.Y
        );
        logHeader.AddChild(DebugButton);

        Log = new LogView(scale);
        Log.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        Log.GuiInput += DismissKeyboard;
        right.AddChild(Log);

        // Issue #58: the Mod Hub covers the whole panel (both columns) instead
        // of living inside the left column — the Workshop browser and mod list
        // need the full width on phones. ShowModManager() swaps it in for the
        // main two-column layout.
        _mainHbox = hbox;
        ModManager = new ModManagerSection(scale);
        ModManager.ConfirmationRequested += (message, onOk, onCancel) =>
            ShowConfirmation(message, onOk, onCancel);
        _panel.Content.AddChild(ModManager);
    }

    private readonly HBoxContainer _mainHbox;

    private readonly float _scale;

    // View-level helper so callers lock every button that could race a cloud
    // or local-save operation with one call. ModManagerButton (SAVE MANAGER)
    // lives here in LauncherView, not inside ActionSection, so
    // Actions.SetSyncBusy alone can't reach it — a device log showed exactly
    // that gap: the user re-tapped SAVE MANAGER while its own KeepCloud apply
    // was still mid-file-pull, since only ActionSection's own buttons were
    // being disabled.
    public void SetCloudOpBusy(bool busy)
    {
        Actions.SetSyncBusy(busy);
        ModManagerButton.Disabled = busy;
        // Issue #58: the Mod Hub entry button (MOD MANAGER) was the one button the
        // cloud-op freeze missed. Lock it too so the user can't open the Mod Hub
        // (and start Workshop downloads that also touch external storage) while a
        // cloud save sync is mid-flight.
        ModsButton.Disabled = busy;
    }

    public void SetStatus(string text) => _statusLabel.Text = text;

    public void AppendLog(string msg) => Log.AppendLog(msg);

    public void AppendColoredLog(string msg, Godot.Color color) => Log.AppendColoredLog(msg, color);

    public void HideAllSections()
    {
        Login.Visible = false;
        Code.Visible = false;
        Download.Visible = false;
        Actions.HideAll();
        ModsButton.Visible = false;
        ModManagerButton.Visible = false;
    }

    public void ShowModManager()
    {
        HideAllSections();
        _mainHbox.Visible = false;
        ModManager.Visible = true;
        ModManager.Refresh();
    }

    public void HideModManager()
    {
        ModManager.Visible = false;
        _mainHbox.Visible = true;
    }

    // Issue #58: flip the launcher between landscape (default) and portrait for the
    // Mod Hub only. Swaps the pinned ContentScaleSize so the whole UI tree
    // re-stretches; the viewport SizeChanged handler (constructor) then resizes the
    // panel. The game sets its own orientation on launch, so this never leaks out.
    // Body of the viewport SizeChanged hook (fold/unfold/rotate/keyboard).
    private void OnViewportSizeChanged()
    {
        var vp = _parent.GetViewport();
        if (vp == null)
            return;
        var newSize = vp.GetVisibleRect().Size;
        _parent.Size = newSize;
        _panel.UpdateSizeFromViewport(newSize);
        PatchHelper.Log($"[Launcher] Viewport SizeChanged -> {newSize}; panel resized");
    }

    // Issue #38: called from LauncherUI.OnExitTree. The root viewport lives for
    // the whole app, so without an explicit disconnect the ctor's SizeChanged
    // connection survives launcher.QueueFree() and throws ObjectDisposedException
    // on every fold/unfold/rotate during gameplay (Fold 7 report: 11 hits/session,
    // one per hinge transition). Idempotent — safe to call more than once.
    public void DetachViewportHook()
    {
        var vp = _hookedViewport;
        var handler = _viewportSizeChangedHandler;
        _hookedViewport = null;
        _viewportSizeChangedHandler = null;
        if (vp == null || handler == null)
            return;
        try
        {
            if (GodotObject.IsInstanceValid(vp))
                vp.SizeChanged -= handler;
            PatchHelper.Log("[Launcher] Viewport SizeChanged hook detached");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[Launcher] Viewport hook detach failed: {ex.Message}");
        }
    }

    public void SetModHubOrientation(bool portrait)
    {
        try
        {
            DisplayServer.ScreenSetOrientation(
                portrait
                    ? DisplayServer.ScreenOrientation.Portrait
                    : DisplayServer.ScreenOrientation.SensorLandscape
            );
            var window = _parent.GetWindow();
            if (window != null)
                window.ContentScaleSize = portrait
                    ? new Vector2I(1080, 1920)
                    : new Vector2I(1920, 1080);
            var vp = _parent.GetViewport();
            if (vp != null)
            {
                var newSize = vp.GetVisibleRect().Size;
                _parent.Size = newSize;
                _panel.UpdateSizeFromViewport(newSize);
            }
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"[Launcher] SetModHubOrientation failed: {ex.Message}");
        }
    }

    public void UpdateKeyboardOffset()
    {
        var kbHeight = DisplayServer.VirtualKeyboardGetHeight();

        // The full-screen Mod Hub already keeps its focused field (the Workshop
        // search box) near the top, above the keyboard. Lifting the whole panel up
        // by the keyboard height then pushes that field — and the tab bar — off the
        // top of the screen, so the user can't see what they're typing. Keep the
        // panel pinned while the Mod Hub is open; the main launcher (compact,
        // centered) still lifts so its lower fields clear the keyboard.
        if (kbHeight > 0 && !ModManager.Visible)
        {
            var windowSize = DisplayServer.WindowGetSize();
            var vpSize = _parent.GetViewport()?.GetVisibleRect().Size ?? new Vector2(1920, 1080);
            var scale = vpSize.Y / windowSize.Y;
            var offset = kbHeight * scale * 0.5f;
            SetPanelVerticalOffset(-offset);
        }
        else
        {
            SetPanelVerticalOffset(0);
        }
    }

    // Runs every frame, so it must not assign _panel.Position: Godot's
    // Control.set_position rebuilds the offsets from the CURRENT size. Opening the
    // Mod Hub makes the panel oversized for a frame (its autowrap labels are still
    // zero-width), and that height would be baked in, leaving the launcher shifted
    // down after the hub closes.
    private void SetPanelVerticalOffset(float offset)
    {
        _panel.OffsetTop = offset;
        _panel.OffsetBottom = offset;
    }

    // Loads the FMOD logo extracted by GodotApp from internal storage.
    private static TextureRect LoadFmodLogo(float scale)
    {
        try
        {
            var logoPath = System.IO.Path.Combine(OS.GetDataDir(), "fmod_logo.png");
            if (!System.IO.File.Exists(logoPath))
            {
                PatchHelper.Log($"FMOD logo not found at {logoPath}");
                return null;
            }

            var bytes = System.IO.File.ReadAllBytes(logoPath);
            var image = new Image();
            image.LoadPngFromBuffer(bytes);

            var tex = ImageTexture.CreateFromImage(image);
            var rect = new TextureRect();
            rect.Texture = tex;
            rect.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
            rect.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            rect.CustomMinimumSize = new Vector2((int)(120 * scale), (int)(30 * scale));
            return rect;
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"Failed to load FMOD logo: {ex.Message}");
            return null;
        }
    }

    public void ShowConfirmation(
        string message,
        Action onConfirmed,
        Action onCancelled = null,
        string okLabel = "OK",
        string cancelLabel = "Cancel"
    )
    {
        var dialog = new StyledDialog(message, _scale, okLabel, cancelLabel);
        dialog.Confirmed += onConfirmed;
        if (onCancelled != null)
            dialog.Cancelled += onCancelled;
        _parent.AddChild(dialog);
    }

    public LauncherUpdateDialog ShowLauncherUpdateDialog(string version)
    {
        var dialog = new LauncherUpdateDialog(version, _scale);
        _parent.AddChild(dialog);
        return dialog;
    }

    // Issue #36 Part A: outcome modal for a manual Local Backup run.
    public void ShowBackupResult(
        bool success,
        int fileCount,
        long totalBytes,
        string backupPath,
        string failureReason
    )
    {
        var dialog = new BackupResultDialog(
            success,
            fileCount,
            totalBytes,
            backupPath,
            failureReason,
            _scale
        );
        _parent.AddChild(dialog);
    }

    public void ShowBranchPicker(
        IReadOnlyList<SteamBranchInfo> branches,
        string currentBranch,
        Action<string> onConfirmed,
        Action onCancelled = null,
        Action onAtlasWipeRequested = null
    )
    {
        var dialog = new BranchPickerDialog(branches, currentBranch, _scale);
        dialog.BranchConfirmed += onConfirmed;
        if (onCancelled != null)
            dialog.Cancelled += onCancelled;
        if (onAtlasWipeRequested != null)
            dialog.AtlasWipeRequested += onAtlasWipeRequested;
        _parent.AddChild(dialog);
    }

    private void DismissKeyboard(InputEvent ev)
    {
        if (
            ev is InputEventMouseButton { Pressed: true } or InputEventScreenTouch { Pressed: true }
        )
            _parent.GetViewport()?.GuiReleaseFocus();
    }
}
