---
name: Misi (DeepSeek Harness)
colors:
  background: '#faf8f3'
  surface: '#ffffff'
  surface-container-lowest: '#ffffff'
  surface-container-low: '#fdfbf7'
  surface-container: '#f5f2ea'
  surface-container-high: '#f1ede4'
  on-background: '#14161a'
  on-surface: '#14161a'
  on-surface-variant: '#4c5260'
  on-surface-tertiary: '#595f6d'
  on-surface-caption: '#646a78'
  outline: '#8e877a'
  outline-variant: '#e4dfd4'
  primary: '#002fa7'
  primary-hover: '#002482'
  on-primary: '#ffffff'
  primary-container: '#e8eefa'
  on-primary-container: '#0e3074'
  link: '#0038c7'
  brand-accent: '#002fa7'
  secondary: '#4c5260'
  on-secondary: '#ffffff'
  tertiary: '#e62e2d'
  on-tertiary: '#ffffff'
  error: '#c81e1e'
  on-error: '#ffffff'
  warning: '#a14b08'
  success: '#16794a'
  dark-background: '#121316'
  dark-surface: '#1b1d22'
  dark-surface-elevated: '#22252b'
  dark-surface-high: '#2a2e36'
  dark-sidebar: '#0d0e11'
  dark-on-surface: '#eceef2'
  dark-on-surface-variant: '#b0b6c2'
  dark-on-surface-tertiary: '#98a0b0'
  dark-on-surface-caption: '#8f97a8'
  dark-outline: '#646c80'
  dark-primary: '#2b5ce0'
  dark-primary-hover: '#3565e6'
  dark-brand-accent: '#5e91ff'
  dark-link: '#6b9aff'
  dark-brand-spark: '#f04747'
  dark-error: '#ff6b6b'
  dark-warning: '#eba33c'
  dark-success: '#2fb36d'
typography:
  hero-title:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, Microsoft YaHei UI, sans-serif
    fontSize: 20px
    fontWeight: '500'
    lineHeight: 28px
    letterSpacing: '-0.01em'
  brand-wordmark:
    fontFamily: Montserrat, Segoe UI Variable, sans-serif
    fontSize: 16px
    fontWeight: '500'
    lineHeight: 24px
    letterSpacing: '0.08em'
  markdown-h1:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 22px
    fontWeight: '700'
    lineHeight: 30px
    letterSpacing: '-0.01em'
  markdown-h2:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 19px
    fontWeight: '700'
    lineHeight: 28px
    letterSpacing: '-0.01em'
  markdown-h3:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 16px
    fontWeight: '700'
    lineHeight: 24px
    letterSpacing: '0'
  body-base:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 14px
    fontWeight: '400'
    lineHeight: 24px
    letterSpacing: '0'
  body-strong:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 14px
    fontWeight: '500'
    lineHeight: 22px
    letterSpacing: '0'
  ui-row:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 13px
    fontWeight: '400'
    lineHeight: 20px
    letterSpacing: '0'
  sidebar-eyebrow:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 11.5px
    fontWeight: '500'
    lineHeight: 20px
    letterSpacing: '0'
  label-sm:
    fontFamily: Segoe UI Variable, -apple-system, PingFang SC, sans-serif
    fontSize: 12px
    fontWeight: '500'
    lineHeight: 18px
    letterSpacing: '0'
  code-block:
    fontFamily: Cascadia Mono, JetBrains Mono, SF Mono, Fira Code, Consolas, monospace
    fontSize: 11px
    fontWeight: '400'
    lineHeight: 19px
    letterSpacing: '0'
rounded:
  xs: 4px
  sm: 6px
  DEFAULT: 8px
  md: 8px
  lg: 10px
  xl: 12px
  panel: 12px
  full: 999px
spacing:
  unit: 4px
  xs: 4px
  sm: 8px
  md: 12px
  lg: 16px
  xl: 24px
  gutter: 16px
  margin-mobile: 16px
  margin-desktop: 24px
---

# Design System: Misi (DeepSeek Harness)

## 1. Visual Theme & Atmosphere

Misi is a plugin-first AI agent workbench built for desktop and web engineering workflows. Light mode adopts a warm editorial paper atmosphere ("Warm Ivory Paper" `#FAF8F3` canvas paired with crisp pure white `#FFFFFF` primary surfaces and warm parchment `#F1EDE4` sidebars), anchored by architectural **Klein Blue** (`#002FA7`) for interactive authority and a restrained **Mecha Red** (`#E62E2D`) spark reserved exclusively for the brand mark. Surfaces stay strictly flat and matte with `0.5px` hairline strokes and soft ambient elevation — deliberately avoiding glassmorphism or decorative blur (including Desktop onboarding) so long transcripts, code diffs, terminals, and multi-panel workspaces remain razor-sharp.

Dark mode shifts into a quiet, low-glare **Graphite Carbon** studio (`#121316` canvas, `#0D0E11` sidebar rail, `#1B1D22`–`#2A2E36` stepped containers) driven by **Luminous Klein Blue** (`#2B5CE0` CTA, `#5E91FF` focus/accent, `#6B9AFF` links/brand text), isolating **Signal Crimson** (`#FF6B6B`) strictly for error states and reserving **Mecha Red** (`#F04747`) strictly for the logo spark. Typography favors calm restraint (`font-weight <= 500` across feature UI, `tabular-nums` for telemetry/timestamps, and compact `13px–14px` operational density), paired with brisk mechanical transitions (`90ms / 140ms / 200ms / 260ms` on `cubic-bezier(0.16, 1, 0.3, 1)`), CSS View Transitions on day/night switches, and `superellipse(1.5)` corner smoothing on supported engines.

## 2. Color Palette & Roles (72/72 WCAG 2.1 AA Calibrated)

### Primary Foundation
- **Warm Ivory Paper** (`#FAF8F3`) — Light base canvas (`--dsw-alias-bg-base`) and startup light `theme-color`.
- **Pure Studio White** (`#FFFFFF`) — Light primary content and composer surface (`--dsw-alias-bg-layer-1`, `--dsw-specific-input-major`).
- **Soft Parchment** (`#FDFBF7`) — Light elevated card and opaque matte menu surface (`--dsw-alias-bg-layer-2`, `--dsw-menu-surface-fill`).
- **Muted Sand** (`#F5F2EA` / `#F1EDE4`) — Light tertiary fill, warm interactive washes, and left sidebar rail (`--dsw-alias-bg-layer-3`, `--dsw-specific-sidebar-fill`).
- **Warm Hairline Stone** (`#E4DFD4` / `#D8D2C5` / `#C9C2B3` / `#8E877A`) — Light `0.5px` border ladder (`--dsw-alias-border-l1` through `l4`; `l4` calibrated to `3.36:1` on base and `3.56:1` on white for WCAG 1.4.11).
- **Graphite Carbon** (`#121316`) — Dark base canvas (`--dsw-alias-bg-base`) and startup dark `theme-color`.
- **Obsidian Rail** (`#0D0E11`) — Dark left sidebar fill (`--dsw-specific-sidebar-fill`).
- **Slate Step 1 / 2 / 3** (`#1B1D22` / `#22252B` / `#2A2E36`) — Dark surface hierarchy (`--dsw-alias-bg-layer-1` to `l3`, menu surface `#1E2127`).
- **Dark Hairline Slate** (`#22252D` / `#2C303A` / `#373C48` / `#646C80`) — Dark `0.5px` border ladder (`l4` calibrated to `3.54:1` on base and `3.21:1` on layer-1).

### Accent & Interactive
- **Klein Blue (Light Primary)** (`#002FA7`, hover `#002482`) — Light primary CTA (`10.69:1` white text), `--dsw-alias-brand-accent`, focus ring, and brand path.
- **Luminous Klein Blue (Dark Primary)** (`#2B5CE0`, hover `#3565E6`) — Dark primary CTA (`5.66:1` rest, `5.05:1` hover with white text) and info button fill (`--dsw-alias-button-info-fill`).
- **Electric Accent & Focus** (`#002FA7` light / `#5E91FF` dark) — `--dsw-alias-brand-accent` and `--dsw-alias-state-business-primary` for focus rings, drop carets, active folders, and timeline highlights (`6.17:1` on dark base, `4.52:1` on dark layer-3).
- **Interactive Links & Brand Text** (`#0038C7` light / `#6B9AFF` dark) — `--dsw-alias-link`, `--dsw-alias-brand-text`, and dark syntax links (`6.80:1` on dark base, `5.62:1` on dark layer-2).
- **Soft Klein Mist / Midnight Tint** (`#E8EEFA` light / `#171E2E` dark) — User message bubbles (`--dsw-specific-bubble`) and active tint accents (`#E8EEFA` light / `#172138` dark).
- **Mecha Red Spark (Brand-Only)** (`#E62E2D` light / `#F04747` dark) — `--dsh-brand-mark-spark` reserved strictly for the logo spark so interactive accents never collide with error semantics.

### Typography & Text Hierarchy
- **Ink Charcoal / Crisp Alabaster** (`#14161A` light / `#ECEEF2` dark) — Primary body and headings (`--dsw-alias-label-primary`, `17.07:1` light / `15.99:1` dark).
- **Slate Ink / Cool Silver** (`#4C5260` light / `#B0B6C2` dark) — Secondary labels and descriptions (`--dsw-alias-label-secondary`, `7.37:1` light / `9.13:1` dark).
- **Calibrated Pewter** (`#595F6D` light / `#98A0B0` dark) — Tertiary metadata, timestamps, compact thinking prose (`--dsw-alias-label-tertiary`, `6.03:1` light base, `5.48:1` light sidebar, `5.18:1` dark layer-3).
- **Legible Caption Slate** (`#646A78` light / `#8F97A8` dark) — Placeholders and quiet captions (`--dsw-alias-label-caption`, `5.11:1` light base, `4.64:1` light sidebar, `4.64:1` dark layer-3).

### Functional States
- **Signal Crimson** (`#C81E1E` light / `#FF6B6B` dark) — Exclusive to error text, failed tool states, danger actions, and invalid borders (`5.41:1` light / `6.69:1` dark).
- **Forest Emerald** (`#16794A` light / `#2FB36D` dark) — Success status and added diff accents (`5.12:1` light / `6.89:1` dark).
- **Burnished Amber** (`#A14B08` light warn-label / `#EBA33C` dark warn-label) — Warning labels and confirmation accents (`5.61:1` light base, `5.35:1` on warn-tertiary; `8.70:1` dark base).
- **Violet Done** (`#7C3AED` light / `#A78BFA` dark) — Completed sub-state and tool chart series.

## 3. Typography & Sidebar Directory Rules

### Hierarchy & Weights
- **UI Sans Stack**: `'Segoe UI Variable', 'Segoe UI', -apple-system, BlinkMacSystemFont, 'Microsoft YaHei UI', 'PingFang SC', sans-serif` — native crispness on Windows 11 and macOS, paired with `text-autospace: normal` in `packages/client/web/src/base.css` (and `no-autospace` inside literal code/terminal containers).
- **Brand Display**: `'Montserrat'` (300/400/500 local WOFF2, preloaded in `apps/web/index.html`) — wide-tracked geometric brand lockup (`0.08em`).
- **Code / Terminal Stack**: `'Cascadia Mono', 'JetBrains Mono', 'SF Mono', 'Fira Code', Consolas, Menlo` (`--ds-font-family-code`) — intentionally omits bare `monospace` tail on Windows to prevent SimSun CJK fallback.
- **Weight Ceiling & Integer Ladder**: Feature UI caps weights at `400` and `500` (bold `600–700` reserved for Markdown headings/strong prose). Markdown headings use `H1 22/30`, `H2 19/28`, `H3 16/24`, `H4 14/24` (scaled by `--dsh-content-font-delta`); `--dsw-font-m-18` is `500 18px/26px`. Feature UI uses integer sizes (`12 / 13 / 14 / 16 / 20px`), with `11.5px / 500` reserved solely for sidebar workspace eyebrow headers. Numeric counters, timestamps, and keycaps enforce `font-variant-numeric: tabular-nums`.

### Sidebar "Mode 3 Stacked" Directory Protocol (`TypesetTitle` + Three-Rail Rows)
- **Three Aligned Vertical Rails**: Left fixed `16px` slot (`16x16` monochrome geometric initial monogram for workspaces; `14px` status/intent linear SVG glyph for sessions), middle fluid `TypesetTitle` column, and right fixed `tabular-nums` timestamp or session-count rail.
- **Pure-Client Script Harmonization**: `TypesetTitle` segments display text via `Intl.Segmenter` without mutating persisted titles — scaling Latin/digit runs to `0.92em` with `0.015em` tracking for optical CJK balance and dimming structural punctuation (`- _ / \ : # ( )`) to `--dsw-alias-label-tertiary`.
- **Code Anchor Extraction & Ink Fade (No `...`)**: Trailing filenames (`*.ts`, `*.css`, `*.md`), `ui-*` package names, and `#123` issue references split into a right monospace sub-slot (`max-width: 46%`). Overflowing titles use a `10px` CSS `mask-image` ink fade instead of ellipsis dots; full unwrapped titles and paths appear on hover via the shared `HoverCard`.

## 4. Brand Mark & Component Stylings

### Misi Brand Mark (`M3` + Hybrid Strategy)
- **Default UI Mark (`< 96px`, including 16px favicons, 24px sidebar, 34px EmptyHero, BrandWordmark, RunningWhaleTail)**: Continuous one-stroke architectural square `M·S` mark in a `100×100` viewBox (`strokeWidth: 6.8`, round caps/joins). The `M` forms a crisp architectural frame in `--dsh-brand-mark-ink` seamlessly continuing into the curved `S` labyrinth in Klein Blue (`--dsh-brand-mark-path`), crowned by a centered Mecha Red spark at `(50, 17)` (`r = 5.8`). Hover and running states trace a single continuous Klein Blue pulse across both strokes (`prefers-reduced-motion` and `forced-colors` guarded).
- **Large Decorative Emblem (`>= 96px` or `variant="full"`)**: Retains the full 30-primitive Brain-Leaf-Maze emblem (`strokeWidth: 2.5`) for hero background watermarks (`home-whale/renderer.ts`) and marketing artwork.

### Buttons & Controls
- **Heights & Radii**: `md` is `36px` tall (`--dsw-radius-md: 8px`, `0 14px` padding, `14px` text); `sm` is `28px` tall (`--dsw-radius-sm: 6px`, `0 10px` padding, `12px` text).
- **Variants**: `primary` solid Klein Blue fill with `--dsw-alias-label-primary-foreground` text, `outline` inset `0.5px` hairline stroke, `ghost` transparent with subtle hover wash, `toolbar` translucent utility fill.
- **Tactile & Input Guards**: `active` press scales to `0.975` over `90ms` ease-out (disabled under `prefers-reduced-motion`). Every hover selector across client packages and `website/` lives inside `@media (hover: hover)`.

### Cards, Menus, Onboarding & Elevated Surfaces
- **Compact Radius Scale (`base.css` + `docs/ui-radius.md`)**: `xs: 4px`, `sm: 6px`, `md: 8px`, `lg: 10px`, `xl: 12px`, `panel: 12px` with global progressive `corner-shape: superellipse(1.5)` and explicit `corner-shape: round` on `50%` circles and `999px` pills.
- **Flat Cards & Onboarding**: `12px` radius (`--dsw-radius-xl`), `0.5px` hairline border, opaque matte layered fills (`--dsw-alias-bg-layer-2`), zero `backdrop-filter` blur.
- **Elevated Overlays**: `border: 0`, opaque matte fill (`--dsw-menu-surface-fill`), composite `--dsw-elevation-*` hairline shadows (rebindable per element via `--dsw-elevation-stroke-color`), and `@media (forced-colors: active)` `1px solid CanvasText` fallback borders across `Modal`, `Menu`, `HoverCard`, `InputBar`, and `ImageAnnotateModal`.

### Navigation, Shell & Accessibility
- **Semantic Three-Column `AppFrame`**: Left `<aside>` sidebar, centered `<main>` conversation/panel column, and collapsible right `complementary` DockKit workbench, separated by keyboard-focusable `role="separator"` `DragHandle` controls (`ArrowLeft`/`ArrowRight` 20px steps).
- **Icon-First Subtraction**: Auxiliary chrome favors clear SVG glyphs paired with desktop tooltips while keeping essential labels; footer copy actions use semantic `<button>` elements.
- **Input Safety & Motion**: All rename and directory-picker dialogs guard CJK IME confirmation via `observeComposition`; overlays use `100dvh` with `100vh` fallback and linear CSS Anchor Positioning; `ImageAnnotateModal` traps/restores focus via `useModalLayer`; every continuous animation (including A2UI `1.4s` indeterminate progress, menu skeleton pulse, terminal cursor blink, boot spinner, and logo trace) honors `prefers-reduced-motion: reduce`; `@media (pointer: coarse)` enforces `16px` text inputs and `>= 28–32px` touch targets.

## 5. Layout Principles

### Grid & Structure
- Full-viewport (`100%` / `100dvh`) desktop-first workbench with zero marketing hero banner — opens directly into either the calm centered `M3` Hero + Workspace Chip + Floating Composer or the active streaming transcript.
- Centered reading column (`--dsh-chat-content-width`) aligned on one shared vertical axis with the composer card (`+16px` wider) and optional docked right Session Panel (`300–360px`).

### Responsive Behavior & Touch
- Primary mobile acceptance floor: `390px` CSS width without horizontal overflow or lost primary actions.
- Mix of `@container` inline-size queries and `@media` breakpoints (`767px` primary split), with strict separation between `@media (hover: hover)`, `@media (pointer: coarse)`, and keyboard modality (`data-input-modality`).

## 6. Design System Notes for Stitch Generation

### Language to Use
- "Quiet, architectural AI engineering workbench on warm ivory paper (`#FAF8F3`) with pure white (`#FFFFFF`) cards, `0.5px` hairline dividers, tight `6px–12px` superellipse corners, and Klein Blue (`#002FA7` light / `#2B5CE0` & `#6B9AFF` dark) interactive accents."
- "Zero glassmorphism blur on menus, dialogs, or onboarding cards; flat matte layered surfaces; weights capped at 500; Mode 3 three-rail sidebar with geometric folder monograms, dimmed punctuation, monospace trailing file badges, and soft ink fade instead of ellipsis."
- "Use the continuous one-stroke architectural square `M·S` brand mark with top red spark at UI sizes (`<= 64px`) and reserve the intricate Brain-Leaf-Maze emblem only for large decorative watermarks (`>= 96px`)."

### Color References
- Warm Ivory Paper (`#FAF8F3`) light canvas / Soft Parchment (`#F1EDE4`) sidebar / Pure Studio White (`#FFFFFF`) composer
- Graphite Carbon (`#121316`) dark canvas / Obsidian Rail (`#0D0E11`) sidebar / Slate (`#1B1D22`–`#2A2E36`) layers
- Klein Blue (`#002FA7` light) & Luminous Klein Blue (`#2B5CE0` CTA / `#5E91FF` accent / `#6B9AFF` link dark)
- Mecha Red (`#E62E2D` light / `#F04747` dark) strictly for the logo spark; Signal Crimson (`#C81E1E` light / `#FF6B6B` dark) strictly for errors
