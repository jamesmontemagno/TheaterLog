---
name: TheaterLog
description: "An intimate cinema diary and private circle for memories made together."
colors:
  cinema-black: "rgb(3.5% 4% 6%)"
  marquee-gold: "rgb(100% 76% 36%)"
typography:
  display:
    fontFamily: "SwiftUI system serif (.serif)"
    fontSize: "Dynamic Type .largeTitle / .title"
    fontWeight: 700
  headline:
    fontFamily: "SwiftUI system"
    fontSize: "Dynamic Type .headline"
  body:
    fontFamily: "SwiftUI system"
    fontSize: "Dynamic Type .body / .subheadline / .footnote"
  label:
    fontFamily: "SwiftUI system"
    fontSize: "Dynamic Type .caption / .caption2"
    letterSpacing: "2pt for selected uppercase eyebrow labels"
  stat:
    fontFamily: "SwiftUI system rounded (.rounded)"
    fontSize: "38pt / 46pt"
    fontWeight: 700
  monospaced:
    fontFamily: "SwiftUI system monospaced (.monospaced)"
    fontSize: "Dynamic Type .body / .title3"
---

# Design System: TheaterLog

## Overview

**Creative North Star: "The Midnight Marquee"**

TheaterLog feels like the warm interval after a screening, when a small circle of friends lingers to compare what stayed with them. A near-black canvas creates a quiet viewing room; a single warm-gold accent points to the people, reactions, and details worth remembering. Serif display moments add a cinematic voice without displacing familiar iOS controls.

The interface is personal and craft-led rather than performative. Poster art carries the film's color and emotion; the surrounding chrome stays restrained, legible, and recognizably native. Keep the copy warm and direct, and avoid loud social-feed or gamified visual conventions.

**Key Characteristics:**
- A near-black stage with one warm-gold signal.
- Cinematic serif headlines paired with familiar system UI typography.
- Poster-led cards, concise diary details, and quiet tonal depth.
- Native SwiftUI controls remain the interface's primary interaction language.

## Colors

The palette is restrained: an app-owned canvas and one warm accent, with iOS semantic colors and materials handling supporting roles. Settings offers Automatic (the default, following system Light/Dark), Light, Dark (Midnight Marquee), and opt-in Retro Web '98. Explicit choices persist on-device; Automatic never selects Retro.

Light keeps the same typography, hierarchy, and component geometry: warm ivory (`#FFFBF4`) replaces Cinema Black, and deep gold (`#734A00`) replaces bright Marquee Gold for readable actions, ratings, and headings. Native semantic text, form surfaces, and materials follow the selected appearance. Dark retains the original palette; Retro retains its neon starfield and square geometry.

### Primary
- **Marquee Gold** (`colors.marquee-gold`): Use for eyebrow labels, ratings, status markers, ownership cues, and selected reactions. It is also the Midnight Marquee tint within screens, not a general-purpose surface color.

### Neutral
- **Cinema Black** (`colors.cinema-black`): The main reading canvas for discovery, diary, and circle surfaces. Keep enough contrast for artwork and text to remain the focus.
- **System semantic foregrounds and materials**: Use SwiftUI's primary and secondary foreground styles and native materials for supporting text, separators, and system controls instead of creating a parallel gray scale.

**The Gold-As-Signal Rule.** In app chrome, Marquee Gold marks meaning; do not spread it across large backgrounds or use it as ambient decoration.

## Typography

- **Display Font:** SwiftUI system serif design (`.serif`, Dynamic Type)
- **Body Font:** SwiftUI system UI font (Dynamic Type)
- **Label/Mono Font:** System caption styles; system monospaced design only for recovery and invite codes.

**Character:** The serif brings a brief cinematic emphasis to a group name, film title, or welcome message. System typography carries navigation, diary entries, forms, and supporting copy so the app remains easy to scan and feels at home on iOS.

### Hierarchy
- **Display** (bold, Dynamic Type `.largeTitle`): Welcome messages, group names, and discovery prompts.
- **Headline** (system `.headline` / `.title`): Movie titles and the lead line inside feed and diary content.
- **Body** (system `.body`, `.subheadline`, and `.footnote`): Reviews, explanations, venue details, and supporting copy.
- **Label** (system `.caption` / `.caption2`): Dates, metadata, labels, and compact status. Selected uppercase eyebrow labels use 2pt tracking.
- **Stat** (bold rounded system numerals, 38pt or 46pt): Diary visit and film counts. These are context-specific sizes, not a global numeric scale.
- **Monospaced** (system monospaced `.body` / `.title3`): Recovery codes and invite codes, where character-by-character distinction helps.

**The Serif-For-Moments Rule.** Use the system serif for a small number of cinematic entry points; keep operational reading and controls in the system UI face.

## Layout

Use native `TabView`, `NavigationStack`, `ScrollView`, `List`, and `Form` structures. The four-tab model keeps Circle, Discover, Log, and Diary as top-level destinations; Settings is a push destination from a gear button in Circle's leading toolbar. Page content scrolls within the selected native navigation stack.

Observed content rhythm is generous but compact enough for a diary: common page insets are 20pt, feed cards use 16pt internal padding, and the feed stack uses 20pt between items. These are component and page values, not a spacing scale. Preserve native form and list insets rather than forcing them into card grids.

Poster discovery uses an adaptive grid with a 140pt minimum column width, 18pt between columns, and 24pt between rows. Keep artwork at its natural 2:3 poster ratio; allow grids and text to reflow with available width and Dynamic Type instead of introducing fixed device breakpoints.

## Elevation & Depth

No custom shadow vocabulary is present. Depth comes from tonal contrast, poster imagery, and OS materials: feed cards use a very subtle light-on-dark surface, status strips use SwiftUI material, and sensitive code surfaces use a quaternary system surface. A soft gold blur is used as onboarding artwork, not as a general card or navigation treatment.

**The Quiet-Depth Rule.** Use tonal surfaces and native materials for separation; do not add custom drop shadows or spread onboarding glow effects across everyday screens.

## Shapes

Cards and image crops use rounded rectangles, with radius following the component rather than a fabricated universal scale: feed cards use 22pt corners, poster cards 16pt, movie imagery 10-14pt, and selected reaction tiles 14pt. Poster cards have a fine, low-contrast outline; feed cards rely on their tonal fill instead.

Keep images clipped to their card silhouette and retain the tall poster shape. Native forms, navigation bars, tab controls, and glass buttons should keep their OS-defined geometry rather than being forced into a custom pill system.

## Components

The sidecar's HTML/CSS items are panel-only structural previews of custom SwiftUI views. Native button, input, and navigation appearance remains OS-owned; use the SwiftUI guidance below as the implementation source.

### Buttons
- **Character:** Native, quietly tactile, and state-aware.
- **Primary:** Use SwiftUI `.glassProminent` for the principal action in onboarding and group setup. Let iOS supply its material, shape, and interaction states.
- **Log Movie:** Use untinted native `.glass` with a semibold system foreground and room above the tab bar.
- **Secondary:** Use `.glass` for supporting actions such as recovery and continuation.
- **Content actions:** Use `.plain` when the whole poster, feed card, or diary row is the tappable target; use `.bordered` for compact secondary choices where already present.
- **States:** Keep native disabled, selected, destructive, and accessibility states. Do not simulate hover behavior in touch-first surfaces.

### Chips
- Reaction choices are compact stacked symbol-and-caption controls, not pill tags. A selected reaction receives a soft gold-tinted rounded rectangle (14pt); an unselected reaction stays visually quiet.
- Use the native segmented picker for the cinema / at-home choice. Do not replace it with a custom chip row.

### Cards / Containers
- **Feed card:** A 94 x 141pt poster crop beside member, title, reaction, rating, date, and optional location. Use a 16pt content inset, 16pt column gap, and 22pt outer corners. In the circle feed, the footer keeps emoji reactions on the left and a quiet accent **Reply** control on the right; replies follow beneath, indented beside a thin outline rule, oldest first. Lists show the newest three with a "View all N replies" toggle; the movie page shows every reply.
- **Poster card:** Lead with a 2:3 image crop, a subtle outline, then a semibold title and secondary year. The image corners are 16pt; keep titles to two lines.
- **Diary row:** Use a 66 x 99pt poster beside title, reaction/rating, date, and privacy or sync cues. Keep this row in the native list rather than wrapping it in another card.

### Inputs
- Use native `Form` sections with SwiftUI `TextField`, `SecureField`, `Picker`, `DatePicker`, and `Toggle` controls. Keep section headings and footers for context, and preserve the system's validation, keyboard, and accessibility behavior.
- Use `.searchable` for movie search. Do not build a visually separate search field over the native search interaction.
- Keep the Discover search field visible in the navigation bar without a pull-down gesture.

### Loading
- At launch, pair the ticket symbol with native progress while the diary opens. For in-page loading, pair a contextual SF Symbol and status label with a compact native spinner. Keep saved content visible during refresh.

### Navigation
- Keep the four top-level destinations in the native tab bar, with system colors and materials in every theme. Use native `NavigationStack` titles and toolbars. Settings is reached from Circle's leading toolbar. SF Symbols provide compact navigation and metadata cues; keep labels available where meaning is not self-evident.

### Rating and Status
- **Rating:** Pair a gold star symbol with a semibold system-formatted value; expose the full rating accessibly.
- **Status:** Use compact caption labels and native material for sync or status strips. Keep secondary status copy subordinate to the diary or feed content.

## Do's and Don'ts

### Do
- Do keep Cinema Black and Marquee Gold in Dark, and warm ivory and deep gold in Light, with accents reserved for meaningful emphasis.
- Do pair display serif moments with system typography for reading, forms, and controls.
- Do let poster artwork anchor discovery, feed, and diary cards while keeping surrounding chrome restrained.
- Do build on native SwiftUI navigation, search, forms, and glass button styles.
- Do preserve Dynamic Type, semantic foreground colors, and native selection states.

### Don't
- Don't add neon accents, rainbow palettes, or cinematic gradients to everyday interface chrome.
- Don't turn the private circle into a gamified scorecard or high-volume social feed.
- Don't invent a global spacing or radius scale, or replace native controls with ornamental imitations.
- Don't use serif or monospaced typography for long reading copy; monospaced text is reserved for codes.
- Don't use Marquee Gold as a large background field or ambient decoration.
