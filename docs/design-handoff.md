# Showflow design handoff

Design canvas (every screen, all states): https://claude.ai/artifact/THMKJnaddsUpmrRoDLFXaU
Pages: Home · Recording · Editor · Dialogs · System · Icons. Build order: Editor → Home → Recording bar → Export → Polish.

## Files

| File | What it is |
|---|---|
| `Tokens.axaml` | Colours for dark and light, type sizes, spacing, radius, control sizes, layout widths, motion |
| `Controls.axaml` | Button, field, toggle, card, dialog, menu, toast, tooltip styles with every state |
| `showflow-tokens.json` | The same tokens in plain JSON, for anything that isn't XAML |

## Wire it up (App.axaml)

```xml
<Application RequestedThemeVariant="Dark" ...>
  <Application.Resources>
    <ResourceDictionary>
      <ResourceDictionary.MergedDictionaries>
        <ResourceInclude Source="avares://Showflow/Styles/Tokens.axaml" />
      </ResourceDictionary.MergedDictionaries>
    </ResourceDictionary>
  </Application.Resources>
  <Application.Styles>
    <FluentTheme />
    <StyleInclude Source="avares://Showflow/Styles/Controls.axaml" />
  </Application.Styles>
</Application>
```

- Fonts: bundle Figtree (400, 500, 600, 700) under `Assets/Fonts` as `AvaloniaResource`.
- Icons: Lucide, stroke 1.75–2, sizes 16 / 18 / 20.
- Theme switch: `Application.Current.RequestedThemeVariant = ThemeVariant.Light` (or `Default` for Match system).
- Always use `{DynamicResource ...}` for brushes so the theme swaps live.

## Glass (the "black, slightly see-through" look)

- **Where:** windows (Home, Settings, Trash) and anything that floats: dialogs, menus, toasts, tooltips, the recording bar, the countdown.
- **Where not:** panels inside a window, and the Editor (normally maximised, and the video must look true to colour).
- **How:** `TransparencyLevelHint="AcrylicBlur, Mica, Blur, None"` on the window, `Background="{DynamicResource Brush.Glass.Window}"`.
- **Fallback:** if `ActualTransparencyLevel` comes back `None` (GNOME, some Linux setups), use the same colour fully opaque. It must look right solid. The glass is a bonus.
- Dialogs sit on `Brush.Scrim` over the app.

## Rules

1. Red (`Brush.Record`) means recording. Never use it for anything else.
2. One primary (light) button per view. Everything else is secondary or ghost.
3. Delete is soft: "Move to Trash" uses `danger` (coral text) and needs no confirm. Only "Delete for good" uses `destructive`, after a confirm.
4. Shortcuts are written in full, `Ctrl+Shift+R`, in tooltips and menus, and are part of the accessible name.
5. Focus ring: 2 px, 2 px gap, keyboard focus only, never removed. High contrast: 3 px `#FFE600`, 2 px borders on every control.
6. Reduce Motion: no pulsing record dot, no sliding menus, countdown numbers swap without scaling.
7. Touch targets 44 px minimum. Body text never below 12 px.

## Component states (also drawn on the System › States screen)

| Component | Default | Hover | Pressed | Disabled | Focus |
|---|---|---|---|---|---|
| Primary | `Primary` bg, `OnPrimary` text | `Primary.Hover` | `Primary.Pressed`, 1 px down | 38% opacity | ring |
| Secondary | `Surface2`, `Border.Strong` | `Surface3`, `Border.Hover` | `Surface1`, 1 px down | 38% | ring |
| Ghost | transparent, `Text2` | `Hover`, `Text` | `Surface2` | 38% | ring |
| Record | `Record` | `Record.Hover` | `Record.Pressed` | 38% | ring |
| Danger | transparent, `Danger.Text`, border | `Danger.Tint` | `Danger.Tint` | 38% | ring |
| Text field | `Bg.Sunken`, `Border` | `Border.Hover` | — | `Surface1`, `Text.Disabled` | `Primary` border 1.5 |
| Field error | `Danger.Text` border 1.5 + 12 px message below | | | | |
| Card | `Surface1`, `Border` | `Border.Hover` | — | — | ring |
| Card selected | `Selection` border 1.5 | | | | |
| Toggle | off `Toggle.Off`, on `Toggle.On` | | | 38% | ring |

## Sizes at a glance

Title bar 40 (Editor top bar 52) · button 40, dialog button 48 · record button 68 · recording bar 64 with 44 px buttons and 48 px Stop · device rows 58, option rows 42 · record panel 352 wide · editor side panel 340, tool rail 64, timeline 280 · cards min 220 wide.

Window sizes: smallest 960 × 600 (2 card columns), designed at 1280 × 800 (3), large up to 5 columns. Editor below 1180 wide: side panel becomes an overlay, tool rail drops its labels.
