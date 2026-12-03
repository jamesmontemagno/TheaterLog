# Android design system

The MAUI Android app is built entirely in C# (no XAML) on .NET MAUI 10 with `UseMaterial3=true`. It mirrors the iOS app's cinematic black-and-gold look using Material 3 components, roles, and motion. The app is dark-only, with two selectable themes under **Settings → Appearance** (see [Themes](#themes)).

## Tokens

`maui/TheaterLog.App/Design/Theme.cs` is the single source of colors, type roles, and global styles.

| Role | Value | Use |
| --- | --- | --- |
| `Canvas` | `#090A0F` | Page background, status/navigation bars |
| `SurfaceLow` → `SurfaceHighest` | `#111219` → `#2B2D37` | Tonal elevation for cards, sheets, fields, and the collapsing app bar |
| `Gold` / `OnGold` | `#FFC25C` / `#090A0F` | Primary actions, active navigation indicator, stars, section overlines |
| `GoldContainer` / `OnGoldContainer` | `#3C2F1B` / `#FFDEA8` | Selected chips and segments, demo banner |
| `OnSurface` / `OnSurfaceVariant` | `#F5F5F7` / `#BABCC7` | Primary and secondary text |
| `Error*` | Material 3 dark error roles | Failed sync, conflicts, destructive confirmation |

The table lists the default Midnight Marquee values; `Palette` reads every role from the active `ColorScheme`.

Type follows the Material 3 scale (`TextRole`). Display and headline roles use **Roboto Serif SemiBold** for the cinematic feel of the iOS titles; title, body, and label roles use the system Roboto (`sans-serif-medium` for emphasis). Recovery and invite codes use `monospace`.

## Themes

`ColorScheme` in `Design/Theme.cs` defines each theme; `Themes.Current` is the active one, saved in Preferences (`app_theme`).

| Theme | Look |
| --- | --- |
| **Midnight Marquee** (default) | The black-and-gold Material 3 design above. |
| **Retro Web ’98** | A GeoCities-style homepage: navy canvas behind a drawn `Starfield`, yellow stars and accents, hot-pink `★ OVERLINES ★`, cyan secondary text, lime outlines, silver table borders and grey bevel-style filled buttons. Corners are square (`CornerScale = 0`); headlines use Android's `casual` face, titles and body `serif`, labels and buttons `monospace`. |

Rules for theme-safe UI:

- Read `Palette`, `Fonts.Serif`/`Fonts.Medium` and `Themes.Radius(...)` when building a view, never in `static readonly` fields. Choosing a theme rebuilds the resources and the main shell (`AppNavigator.ChangeTheme`), then reopens Settings.
- Scale every corner radius with `Themes.Radius`; `Ui.Card`, `PressableView` and `Artwork` already do.
- Native Android resources (`colors.xml`, `styles.xml`, splash) keep the Midnight values, so system dialogs and pickers use the gold accent in both themes.

## Fonts and icons

| File | Contents | License |
| --- | --- | --- |
| `MaterialSymbolsRounded.ttf` | Material Symbols Rounded, static instance `FILL=0 wght=400 GRAD=0 opsz=24`, subset to the icons below | Apache 2.0 (`MaterialSymbols-LICENSE.txt`) |
| `MaterialSymbolsRoundedFilled.ttf` | Same with `FILL=1`, used for selected navigation items and filled stars/hearts | Apache 2.0 |
| `RobotoSerif-SemiBold.ttf` | Roboto Serif static instance `wght=600 opsz=36 wdth=100 GRAD=0`; all glyphs kept so non-Latin circle names render | SIL OFL 1.1 (`RobotoSerif-OFL.txt`) |

Both licenses are packaged with the app and listed on **Settings → Licenses**.

Icon constants live in `Design/Icons.cs`. The symbol fonts contain only these 63 glyphs:

```text
groups search add_circle confirmation_number settings star star_half favorite lock group sync schedule warning
share edit delete refresh visibility visibility_off key key_off movie wifi_off slideshow save location_on home
theaters calendar_today check_circle info content_copy autorenew link_off logout person_remove swap_horiz
workspace_premium more_vert expand_more expand_less chevron_right close person_add group_add history upcoming
delete_forever person_off restart_alt description open_in_new check rate_review error download arrow_forward
person cloud_done cloud_off arrow_back add redeem
```

`favorite` (heart) is reserved for Favorites and `redeem` (gift) for the wishlist; neither is reused for the other.

To add an icon, append its name to the list (`names.txt`), rebuild both subsets, add the constant to `Icons.cs`, and confirm every constant is in the font's cmap. Download `MaterialSymbolsRounded[FILL,GRAD,opsz,wght].ttf` and its `.codepoints` file from `google/material-design-icons/variablefont`, then run with `fonttools` installed:

```sh
UNICODES=$(python3 -c "import sys;cp=dict(l.split() for l in open('MaterialSymbolsRounded[FILL,GRAD,opsz,wght].codepoints'));print(','.join(cp[n] for n in open('names.txt').read().split()))")
for FILL in 0 1; do
  python3 -m fontTools.varLib.instancer 'MaterialSymbolsRounded[FILL,GRAD,opsz,wght].ttf' FILL=$FILL wght=400 GRAD=0 opsz=24 -q -o instance.ttf
  python3 -m fontTools.subset instance.ttf --unicodes="$UNICODES" --layout-features= --no-hinting --desubroutinize \
    --output-file=$([ $FILL = 0 ] && echo MaterialSymbolsRounded.ttf || echo MaterialSymbolsRoundedFilled.ttf)
done
```

Layout tables (ligatures) are dropped, so icons are addressed by codepoint only. MAUI does not animate variable-font axes; selected and unselected states swap between the two static fonts.

## Components

`Design/Components.cs` and `Design/Cards.cs` provide the reusable pieces: `Ui` factories for buttons, icon buttons, cards, sections, list items, chips, stars, and empty states; `Field` (labelled outlined input), `SegmentedControl`, `Artwork` (poster/backdrop with placeholder), `Snackbar`, and `PressableView`, which places a transparent Material button over arbitrary content for the ripple, focus, and a single TalkBack description. `FeedCard`, `PosterCard`, and `DiaryRow` build on it.

Implementation rules learned on device:

- **Size list items during measure.** Inside `CollectionView` (RecyclerView), never set `HeightRequest` from `SizeChanged`; it causes a continuous layout loop. `Artwork.AspectRatio` computes poster height in `MeasureOverride` instead.
- **Text inputs.** Material 3 `EntryHandler2` wraps entries in an outlined `TextInputLayout`, which doubles TheaterLog's own field frame. `Platforms/Android/TextInputs.cs` restores the classic `Entry`/`Editor` handlers and clears the native underline tint on entries, editors, and date pickers. The date picker keeps the Material 3 handler, so it still opens the Material calendar dialog.
- **Edge-to-edge.** Pages draw behind the status bar where artwork benefits (movie detail backdrop) and pad elsewhere. Movie detail fades in a `SurfaceLow` top app bar with the title once the hero scrolls away.
- **Accessibility.** Decorative artwork is excluded from the accessibility tree, icon buttons are 48 dp with descriptions, headings carry semantic levels, and snackbars are announced.
- **Privacy.** Recents thumbnails are disabled on Android 13+ (best-effort cover on older versions), and the recovery-code page sets `FLAG_SECURE`.

Destructive action-sheet buttons use the platform accent color; MAUI does not expose per-button styling for `DisplayActionSheet`.
