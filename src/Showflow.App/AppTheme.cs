using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;

namespace Showflow.App;

/// <summary>
/// Dark, light or the system's choice. The colours come from the designer's Styles/Tokens.axaml, read once at
/// start-up. Each becomes one shared brush that the styles and the code both use, so switching theme recolours
/// everything at once, including the colours set from code.
/// </summary>
internal static class AppTheme
{
    public enum Mode { Dark, Light, System }

    private static readonly Dictionary<string, (SolidColorBrush Brush, Color Dark, Color Light)> Brushes = [];

    /// <summary>A token's brush by the designer's name, like "Brush.Text2".</summary>
    public static SolidColorBrush Get(string key) => Brushes.TryGetValue(key, out var b) ? b.Brush : throw new KeyNotFoundException($"No design token called {key}.");

    public static SolidColorBrush Window => Get("Brush.Bg.Window");
    public static SolidColorBrush Sunken => Get("Brush.Bg.Sunken");
    public static SolidColorBrush Surface1 => Get("Brush.Surface1");
    public static SolidColorBrush Surface2 => Get("Brush.Surface2");
    public static SolidColorBrush Surface3 => Get("Brush.Surface3");
    public static SolidColorBrush Hover => Get("Brush.Hover");
    public static SolidColorBrush Border => Get("Brush.Border");
    public static SolidColorBrush BorderStrong => Get("Brush.Border.Strong");
    public static SolidColorBrush Text => Get("Brush.Text");
    public static SolidColorBrush Text2 => Get("Brush.Text2");
    public static SolidColorBrush Text3 => Get("Brush.Text3");
    public static SolidColorBrush Primary => Get("Brush.Primary");
    public static SolidColorBrush OnPrimary => Get("Brush.OnPrimary");
    public static SolidColorBrush Record => Get("Brush.Record");
    public static SolidColorBrush Success => Get("Brush.Success");
    public static SolidColorBrush SuccessText => Get("Brush.Success.Text");
    public static SolidColorBrush Warning => Get("Brush.Warning");
    public static SolidColorBrush WarningText => Get("Brush.Warning.Text");
    public static SolidColorBrush DangerText => Get("Brush.Danger.Text");
    public static SolidColorBrush Selection => Get("Brush.Selection");
    public static SolidColorBrush GlassWindow => Get("Brush.Glass.Window");

    /// <summary>Fluent's own resource names, pointed at the design's brushes so built-in controls match.</summary>
    private static readonly (string Key, string Token)[] Fluent =
    [
        ("ButtonBackground", "Brush.Surface2"), ("ButtonBackgroundPointerOver", "Brush.Surface3"), ("ButtonBackgroundPressed", "Brush.Surface1"), ("ButtonBackgroundDisabled", "Brush.Surface2"),
        ("ButtonForeground", "Brush.Text"), ("ButtonForegroundPointerOver", "Brush.Text"), ("ButtonForegroundPressed", "Brush.Text"), ("ButtonForegroundDisabled", "Brush.Text"),
        ("ButtonBorderBrush", "Brush.Border.Strong"), ("ButtonBorderBrushPointerOver", "Brush.Border.Hover"), ("ButtonBorderBrushPressed", "Brush.Border.Hover"), ("ButtonBorderBrushDisabled", "Brush.Border"),
        ("ComboBoxBackground", "Brush.Surface2"), ("ComboBoxBackgroundPointerOver", "Brush.Surface3"), ("ComboBoxBackgroundPressed", "Brush.Surface1"), ("ComboBoxBackgroundFocused", "Brush.Surface2"),
        ("ComboBoxBorderBrush", "Brush.Border.Strong"), ("ComboBoxBorderBrushPointerOver", "Brush.Border.Hover"), ("ComboBoxBorderBrushPressed", "Brush.Border.Hover"),
        ("ComboBoxForeground", "Brush.Text"), ("ComboBoxForegroundFocused", "Brush.Text"), ("ComboBoxDropDownBackground", "Brush.Surface2"), ("ComboBoxDropDownBorderBrush", "Brush.Border.Strong"),
        ("ComboBoxItemBackgroundPointerOver", "Brush.Hover"), ("ComboBoxItemBackgroundSelected", "Brush.Surface3"), ("ComboBoxItemBackgroundSelectedPointerOver", "Brush.Surface3"),
        ("MenuFlyoutPresenterBackground", "Brush.Glass.Menu"), ("MenuFlyoutPresenterBorderBrush", "Brush.Border.Glass"), ("MenuFlyoutItemBackgroundPointerOver", "Brush.Hover"),
        ("FlyoutPresenterBackground", "Brush.Glass.Menu"), ("FlyoutBorderThemeBrush", "Brush.Border.Glass"),
        ("TextControlBackground", "Brush.Bg.Sunken"), ("TextControlBackgroundPointerOver", "Brush.Bg.Sunken"), ("TextControlBackgroundFocused", "Brush.Bg.Sunken"),
        ("TextControlBorderBrush", "Brush.Border"), ("TextControlBorderBrushPointerOver", "Brush.Border.Hover"), ("TextControlBorderBrushFocused", "Brush.Primary"),
        ("TextControlForeground", "Brush.Text"), ("TextControlForegroundFocused", "Brush.Text"), ("TextControlPlaceholderForeground", "Brush.Text3"), ("TextControlPlaceholderForegroundFocused", "Brush.Text3"),
        ("ExpanderHeaderBackground", "Brush.Surface2"), ("ExpanderHeaderBackgroundPointerOver", "Brush.Surface3"), ("ExpanderHeaderBackgroundPressed", "Brush.Surface2"),
        ("ExpanderContentBackground", "Brush.Surface1"), ("ToolTipBackground", "Brush.Glass.Menu"), ("ToolTipBorderBrush", "Brush.Border.Glass"), ("ToolTipForeground", "Brush.Text"),
        ("CheckBoxCheckBackgroundFillChecked", "Brush.Primary"), ("CheckBoxCheckBackgroundFillCheckedPointerOver", "Brush.Primary.Hover"), ("CheckBoxCheckBackgroundFillCheckedPressed", "Brush.Primary.Pressed"),
        ("CheckBoxCheckGlyphForegroundChecked", "Brush.OnPrimary"), ("CheckBoxCheckGlyphForegroundCheckedPointerOver", "Brush.OnPrimary"), ("CheckBoxCheckGlyphForegroundCheckedPressed", "Brush.OnPrimary"),
        ("CheckBoxCheckBackgroundStrokeChecked", "Brush.Primary"), ("CheckBoxCheckBackgroundStrokeCheckedPointerOver", "Brush.Primary.Hover"),
        ("ToggleSwitchFillOn", "Brush.Toggle.On"), ("ToggleSwitchFillOnPointerOver", "Brush.Toggle.On"), ("ToggleSwitchFillOnPressed", "Brush.Toggle.On"),
        ("ToggleSwitchFillOff", "Brush.Toggle.Off"), ("ToggleSwitchFillOffPointerOver", "Brush.Toggle.Off"), ("ToggleSwitchStrokeOff", "Brush.Toggle.Off"), ("ToggleSwitchStrokeOffPointerOver", "Brush.Toggle.Off"),
        ("ToggleSwitchKnobFillOff", "Brush.Text"), ("ToggleSwitchKnobFillOffPointerOver", "Brush.Text"), ("ToggleSwitchKnobFillOn", "Brush.Text"), ("ToggleSwitchKnobFillOnPointerOver", "Brush.Text"),
        ("SliderTrackValueFill", "Brush.Text"), ("SliderTrackValueFillPointerOver", "Brush.Text"), ("SliderTrackValueFillPressed", "Brush.Text"),
        ("SliderThumbBackground", "Brush.Text"), ("SliderThumbBackgroundPointerOver", "Brush.Text"), ("SliderThumbBackgroundPressed", "Brush.Text"),
        ("SliderTrackFill", "Brush.Surface3"), ("SliderTrackFillPointerOver", "Brush.Surface3"), ("SliderTrackFillPressed", "Brush.Surface3"),
        ("ProgressBarForeground", "Brush.Selection"), ("ProgressBarBackground", "Brush.Surface3"),
        ("RadioButtonOuterEllipseCheckedStroke", "Brush.Text"), ("RadioButtonOuterEllipseCheckedFill", "Brush.Text"), ("RadioButtonCheckGlyphFill", "Brush.OnPrimary"),
        ("ListBoxItemBackgroundSelected", "Brush.Surface3"), ("ListBoxItemBackgroundSelectedPointerOver", "Brush.Surface3"), ("ListBoxItemBackgroundPointerOver", "Brush.Hover"),
        ("ScrollBarThumbFill", "Brush.Border.Hover"), ("ScrollBarThumbFillPointerOver", "Brush.Text3"),
    ];

    public static Mode Chosen { get; private set; } = Mode.Dark;
    public static bool IsLight { get; private set; }
    public static event Action? Changed;

    /// <summary>Reads the designer's colours and puts one shared brush per token into the app's resources.</summary>
    public static void Install(Application app)
    {
        var tokens = app.Resources.MergedDictionaries.OfType<IResourceProvider>()
            .Select(p => p as ResourceDictionary ?? (p as Avalonia.Markup.Xaml.Styling.ResourceInclude)?.Loaded as ResourceDictionary).FirstOrDefault(d => d?.ThemeDictionaries.Count > 0)
            ?? throw new InvalidOperationException("Styles/Tokens.axaml is missing from App.axaml.");
        var dark = (ResourceDictionary)tokens.ThemeDictionaries[ThemeVariant.Dark];
        var light = (ResourceDictionary)tokens.ThemeDictionaries[ThemeVariant.Light];
        // TryGetResource rather than enumerating: compiled resources are only built when first asked for.
        foreach (var name in dark.Keys.OfType<string>().ToList())
            if (dark.TryGetResource(name, null, out var d) && d is ISolidColorBrush db && light.TryGetResource(name, null, out var l) && l is ISolidColorBrush lb)
                Brushes[name] = (new SolidColorBrush(db.Color), db.Color, lb.Color);
        if (Brushes.Count == 0) throw new InvalidOperationException("No colours could be read from Styles/Tokens.axaml.");
        foreach (var (key, b) in Brushes) app.Resources[key] = b.Brush;
        foreach (var (key, token) in Fluent) app.Resources[key] = Get(token);
        if (app.PlatformSettings is { } p) p.ColorValuesChanged += (_, _) => { if (Chosen == Mode.System) Apply(Mode.System); };
    }

    public static void Apply(Mode mode)
    {
        Chosen = mode;
        var light = mode == Mode.Light || (mode == Mode.System && Application.Current?.PlatformSettings?.GetColorValues().ThemeVariant == PlatformThemeVariant.Light);
        IsLight = light;
        foreach (var (_, b) in Brushes) b.Brush.Color = light ? b.Light : b.Dark;
        if (Application.Current is { } app) app.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        Changed?.Invoke();
    }

    public static Mode Parse(string? s) => Enum.TryParse<Mode>(s, true, out var m) ? m : Mode.Dark;

    /// <summary>The markup colours a person can pick for a box, arrow or text. They don't change with the theme.</summary>
    public static readonly string[] Markup = ["#FF5A4E", "#FFB020", "#2FBF71", "#3B82F6", "#8B5CF6", "#F2F2F4", "#111111"];
    public const string Highlight = "#FFD84D", Zoom = "#8B5CF6";

    /// <summary>
    /// Glass for windows that support it (Windows 11, macOS, some Linux desktops); the same colour solid elsewhere.
    /// The design keeps the editor solid so the video looks true.
    /// </summary>
    public static void Glass(Window w, bool on)
    {
        var first = !GlassOn.ContainsKey(w);
        GlassOn[w] = on;
        w.TransparencyLevelHint = on && !Solid ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Mica, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None] : [WindowTransparencyLevel.None];
        Paint(w);
        if (first) w.PropertyChanged += (_, e) => { if (e.Property == TopLevel.ActualTransparencyLevelProperty) Paint(w); };
    }
    private static readonly Dictionary<Window, bool> GlassOn = [];
    private static void Paint(Window w) => w.Background = GlassOn.GetValueOrDefault(w) && !Solid && w.ActualTransparencyLevel != WindowTransparencyLevel.None ? GlassWindow : Window;

    /// <summary>Settings › Accessibility › Reduce transparency.</summary>
    public static bool Solid { get; set; }
}
