# UX tokens: the Vaani design system (redesign, December 2026)

Single source of truth for the redesigned native shell. Code lives in `src/VAANI.Shell/Theme/`:
`Tokens.xaml` (colours, brushes, radii, spacing, type, effects, durations), `Icons.xaml` (25 icons + `IconPath` styles),
`Theme.Dark.xaml` (styles; it merges Tokens.xaml and Icons.xaml itself so any window that loads it gets everything),
`Tokens.cs` (hex constants + contrast maths, kept equal to the XAML by `TokensXamlTests`), `Motion.cs`, `UiText*.cs`.
Look: deep black-navy, cyan/violet glow, glass panels. Segoe UI Variable Text, Segoe UI, Nirmala UI (Devanagari).

## Colour tokens

| Key (Color / Brush) | Hex | Use |
|---|---|---|
| Night0 | `#070C26` | window base, deepest surface |
| Night1 | `#0B1442` | panel base |
| Night2 | `#0E1A55` | raised fill (selected rail item, switch track) |
| Ink | `#F4F6FF` | primary text |
| InkSoft | `#A9B1D6` | secondary text, icons at rest |
| InkMuted | `#8A94C2` | captions, overlines (still AA on glass) |
| Line | `#14FFFFFF` | hairline borders |
| Primary | `#0B3CF2` | brand blue, accent gradient start |
| PrimaryHi | `#5B7BFF` | hover borders, links, selected edge |
| Pulse | `#FF8F3C` | the heartbeat / "she is active" accent, small notices |
| Ok / Warn / Bad | `#12A36A` / `#D98A0B` / `#D9383A` | status; Bad is for large text, borders, fills (white text on it passes) |
| Cyan | `#38E1FF` | focus ring, hover glow, drag handle |
| Violet | `#8B5CFF` | backdrop glow, decorative |
| VioletDeep | `#6B3FF0` | gradient end where white text sits (Violet itself is only 4.2:1 for white) |

Composite brushes: `WindowBackdropBrush` (Night0 + Primary glow top-left + violet glow bottom-right + faint cyan top-right, all under 35 %),
`GlassBrush` (80 %, `#CC111C57` to `#CC0B1442`), `GlassStrongBrush` (92 %, `#EB131F5E` to `#EB0B1442`),
`GlassBorderBrush` (white 12 % to 4 % top to bottom, the glass edge), `AccentGradientBrush` (Primary to VioletDeep),
`UserBubbleBrush` (`#1E3FD0` to `#5B3FD8`, Ink text), `StageVignetteBrush` (clear centre, Night0 edge), `FocusRingBrush` (Cyan).
Old keys kept: `PanelBrush`, `PanelEdgeBrush`, `RaisedBrush`, `KeyLightBrush`, `PlateBrush`, `PrimaryDeepBrush`, `HoverBrush`, `PressedBrush`.

### Glass recipe
`Border Style="{StaticResource GlassPanel}"` = GlassBrush fill + GlassBorderBrush 1 px + RadiusM + ShadowSoft.
`GlassCard` = GlassStrongBrush + RadiusL + PadCard (24). Put glass over `WindowBackdropBrush`, never over a bright image without
checking contrast (the contrast test composites over the worst backdrop). One blur-free layer only: no BlurEffect (native WPF, cheap).

## Type scale (all with line height 1.45 for Devanagari matras)

| Style | Size / line | Weight | Brush |
|---|---|---|---|
| Text.Caption | 12 / 17.4 | regular | InkMuted |
| Text.Overline, SectionHeader | 12 / 17.4 | semibold | InkMuted (no upper-casing: Devanagari has no case) |
| Text.Body | 15 / 21.75 | regular | Ink |
| Text.BodyLarge | 17 / 24.65 | regular | Ink |
| Text.Title | 20 / 29 | semibold | Ink |
| Text.Subtitle | 24 / 34.8 | semibold | Ink |
| Text.Display | 28 / 40.6 | semibold | Ink |

Number keys: `FontCaption 12, FontBody 15, FontBodyL 17, FontTitle 20, FontSubtitle 24, FontDisplay 28`, `LineCaption ... LineDisplay`.
Old keys `CaptionSize BodySize CardTitleSize PresenceSize BodyLineHeight` and styles `CaptionText CardTitleText PresenceText` still work.
The implicit TextBlock style sets `UiFont` (so Hindi falls through Segoe UI to Nirmala UI), but not Foreground (inherits).

## Spacing and radii
Grid (sys:Double): `Space1..Space6` = 4, 8, 16, 24, 32, 48. Thickness: `PadCard` 24, `PadPanel` 16.
Radii (CornerRadius): `RadiusS` 8, `RadiusM` 12, `RadiusL` 20, `RadiusPill` 999 (old: `ControlRadius` 8, `CardRadius` 12).
Hit targets: 40 px icon buttons, 34 px minimum for text buttons, 24 px absolute minimum (chips).

## Effects and motion
`ShadowSoft` (soft black, panels), `GlowCyan` and `GlowPrimary` (hover and focus of a SINGLE control; never on lists, never more than one glowing
element per region, they cost GPU). Durations: `Motion.Fast` 150 ms, `Motion.Base` 200 ms, `Motion.Slow` 250 ms. Rules: every animation 150-250 ms
and interruptible (the breathing pulse excepted); `Motion.ReduceMotion` (follows Windows "animation effects", test override via the setter,
`Motion.ResetReduceMotion()`) turns animation off: elements are simply shown. `Motion.FadeInOnLoad="True"` fades 0 to 1 and slides 8 px up over 200 ms
on first Loaded. `Motion.SlideIn` and `Motion.PulseMode` are unchanged.

## Controls (Theme.Dark.xaml)
Implicit styles: Button (ghost), ToggleButton (= `SwitchToggle`), TextBox, CheckBox, ComboBox, ScrollBar (8 px, rounded, cyan while dragged), ToolTip (glass).
Named: `PrimaryButton` (accent gradient, white text, cyan edge + glow on hover), `DangerButton`, `GhostButton`, `PillButton` (glass pill),
`IconButton` (40 px round, cyan ring + glow on hover), `ChipButton`, `ChipToggle`, `StatusChip` (Border), `RoundTextBox` (radius 24, cyan glow on focus),
`RailButton`, `SwitchToggle`, `GlassPanel`, `GlassCard`, `PanelBorder`, `RaisedCard`, `SelectableText`, `FocusRing` (2 px Cyan, the FocusVisualStyle).
Every control that can take focus must show it: use a style that keeps `FocusVisualStyle="{StaticResource FocusRing}"`, or draw its own ring.

## Icons
25 outline icons on a 24 x 24 grid, designed for Path STROKE (no fill), round caps and joins, 1.75 stroke at 24 px.
`Icon.Talk Research Screen Memory Settings Mic MicOff Send Stop Lock Brain Cloud Wallet Power Collapse Expand Work Globe Menu Close Info Speaker Shield Sparkle Folder`.
```xml
<Button Style="{StaticResource IconButton}" AutomationProperties.Name="Mute microphone">
    <Path Data="{StaticResource Icon.Mic}" Style="{StaticResource IconPath}"/>   <!-- 20 px; IconPath16, IconPath24 -->
</Button>
```
The stroke follows the inherited text `Foreground` (`TextElement.Foreground`), so a button's foreground colours its icon, hover included. Sizes scale by
LayoutTransform (the stroke scales too). Give the icon-only control an `AutomationProperties.Name`. A sheet of all icons is rendered by
`VAANI_UX_ICON_SHEET=<path.png> dotnet test --filter IconSheetTests`.

## UiText partial tables
`UiText` is `static partial`. Each module adds strings in its own file, merged lazily on the first lookup (never in a static initialiser):
`UiTextStage.cs` (stage/avatar), `UiTextShell.cs` (ribbon/rail/drawer/first-run), `UiTextViews.cs` (other views); `UiTextVoice.cs` (voice) adds through its own static constructor.
```csharp
private static readonly (string Key, string En, string Hi, string Hinglish)[] StageEntries =
{
    ("stage.listening", "Listening", "सुन रही हूँ", "Sun rahi hoon"),
};
```
Rules: all three texts non-empty, Hindi contains Devanagari (brand names may stay Latin only if allow-listed in `LocalizationPresenceTests`), a key must not appear in two
UiText*.cs tables (a unit test fails, runtime does not throw), an extension key overrides a key of the old main table. XAML: `{th:Loc key}` or `{th:LiveLoc key}`.

## Contrast (WCAG 2.x, translucent glass composited over the worst backdrop: Night0, Primary glow, violet glow, both)

| Pair | Worst-case ratio | Needed |
|---|---|---|
| Ink on Glass / GlassStrong | 13.7 : 1 | 7 |
| InkSoft on Glass / GlassStrong | 7.0 : 1 | 4.5 |
| InkMuted on Glass / GlassStrong | 5.0 : 1 (6.5 on Night0, 5.5 on Night2) | 4.5 |
| Pulse on glass | 6.5 : 1 | 4.5 |
| Ok on glass | 4.5 : 1 | 4.5 |
| Warn on glass | 5.3 : 1 | 4.5 |
| Ink on UserBubble (lightest stop) | 6.2 : 1 | 4.5 |
| White on PrimaryButton gradient (VioletDeep end) | 5.8 : 1 (Primary end 7.1) | 4.5 |
| White on DangerButton (Bad) | 4.6 : 1 | 4.5 |
| Cyan focus ring on glass / Night / accent button | 9.4 / 11+ / 3.7 : 1 | 3 |
| PrimaryHi border on glass | 4.0 : 1 | 3 |
| Bad as large text or border on glass | 3.2 : 1 | 3 (never body text) |

Tests: `src/VAANI.Tests/Ux/ContrastTests.cs`, `TokensXamlTests.cs` (keys, values, Tokens.cs equals XAML, icons on the grid, IconPath sizes, ReduceMotion),
`LocalizationPresenceTests.cs`, `AutomationAndFocusTests.cs`, `MainViewModelUxTests.cs`, `IconSheetTests.cs`.
