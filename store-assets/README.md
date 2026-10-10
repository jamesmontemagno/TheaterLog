# TheaterLog App Store assets

Run `python3 store-assets/generate_assets.py` from the repository root to regenerate the compositions from `source-captures/`. The generator uses Pillow and the Georgia/Arial fonts included with macOS.

## Exports

- `app-store/iphone-6.3/`: five portrait screenshots at 1206 × 2622.
- `app-store/iphone-6.1/`: five portrait screenshots at 1179 × 2556.
- `app-store/ipad-13/`: five portrait screenshots at 2064 × 2752.
- `app-store/ipad-12.9/`: five portrait screenshots at 2048 × 2732.
- `product-page/`: headers at 5244 × 2950 and 3840 × 1646.
- `search-art/`: search artwork at 5244 × 2950, 3840 × 2560, and 1920 × 1280.
- `app-store-preview.jpg`: contact sheet for reviewing the iPhone 6.3-inch and iPad 13-inch sets.

The compositions retain real demo-mode app screens but crop out the demo-only status banner. They are portrait screenshots; no landscape screenshots are included.

## Artwork rights

The in-app captures contain movie posters and backdrops supplied by TMDB. The app's existing attribution is visible on its Discover screen, but that attribution alone does not establish a license for App Store promotional use. Confirm current TMDB API, attribution, and underlying artwork permissions before submitting these assets. The product-page header and search-art files use original vector shapes and typography and contain no movie artwork.
