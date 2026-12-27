# TheaterLog store assets

Run `python3 store-assets/generate_assets.py` from the repository root to regenerate every composition from the raw captures in `ios/source-captures/` and `android/source-captures/`. The generator uses Pillow and the Georgia/Arial fonts included with macOS, falling back to the Windows copies (also from WSL).

The compositions retain demo-mode app screens but crop out the status bar and the demo-only banner. Demo movies use fictional titles and original artwork from `website/images/fictional/`. They are portrait screenshots; no landscape screenshots are included.

The checked-in captures were taken before the fictional demo catalog and the My Log rename, then retouched to match: posters, backdrops, titles, years, and overviews were replaced with the fictional catalog, and the Diary tab and heading were relabelled My Log. Fresh captures from the current demo build can replace them at any time.

## iOS (`ios/`)

- `app-store/iphone-6.3/`: five portrait screenshots at 1206 × 2622.
- `app-store/iphone-6.1/`: five portrait screenshots at 1179 × 2556.
- `app-store/ipad-13/`: five portrait screenshots at 2064 × 2752.
- `app-store/ipad-12.9/`: five portrait screenshots at 2048 × 2732.
- `product-page/`: headers at 5244 × 2950 and 3840 × 1646.
- `search-art/`: search artwork at 5244 × 2950, 3840 × 2560, and 1920 × 1280.
- `app-store-preview.jpg`: contact sheet for reviewing the iPhone 6.3-inch and iPad 13-inch sets.

## Android (`android/`)

- `play-store/phone/`: five 9:16 phone screenshots at 1080 × 1920, 24-bit PNG with no alpha.
- `play-store/feature-graphic-1024x500.png`: feature graphic, 24-bit PNG with no alpha.
- `play-store/icon-512.png`: 512 × 512 32-bit PNG app icon, resized from the shared `AppIcon.png` that the Android launcher icon also uses.
- `play-store-preview.jpg`: contact sheet for reviewing the Play set.

These match the Google Play Console requirements: each screenshot side is between 320 and 3840 px with the long side no more than twice the short side, and at least four 1080 px 9:16 screenshots keep the listing eligible for promotion. No tablet screenshots are included.

Suggested Play Console alt text:

| Screenshot | Alt text |
| --- | --- |
| `01-private-circle` | Circle feed showing friends' recent movie viewings with reactions, star ratings, and short reviews. |
| `02-friends-reactions` | Movie detail page with a log button, your viewing count, and the circle's 4.8 average rating. |
| `03-log-a-viewing` | Log a movie viewing form with reaction choices, a five-star rating, date, and cinema venue. |
| `04-personal-diary` | Personal log with cinema visit totals and a list of logged movies, ratings, and venues. |
| `05-find-your-next-film` | Discover screen with movie search, upcoming and recent search tabs, and a grid of sample film posters. |

### Recapturing Android screens

1. Build the demo APK: `dotnet build maui/TheaterLog.App/TheaterLog.App.csproj -c Release -p:TheaterLogDemoMode=true -o /tmp/theaterlog-demo`, then install `com.refractored.theaterlog-Signed.apk` on a Pixel 9 (API 36, 1080 × 2424) emulator.
2. Clean up the status bar with SystemUI demo mode:

   ```sh
   adb shell settings put global sysui_demo_allowed 1
   adb shell am broadcast -a com.android.systemui.demo -e command enter
   adb shell am broadcast -a com.android.systemui.demo -e command clock -e hhmm 1200
   adb shell am broadcast -a com.android.systemui.demo -e command battery -e level 100 -e plugged false
   adb shell am broadcast -a com.android.systemui.demo -e command network -e wifi show -e level 4 -e fully true
   adb shell am broadcast -a com.android.systemui.demo -e command network -e mobile hide
   adb shell am broadcast -a com.android.systemui.demo -e command notifications -e visible false
   ```

3. Capture Circle, a movie detail, the Log form, My Log, and Discover with `adb exec-out screencap -p`, saving them over the matching `android/source-captures/phone-*.png` files.

The generator expects the 1080 × 2424 layout: it drops the 142 px status bar and the 110 px demo banner. The movie detail screen has no banner, so it drops the same height of blank space just above the navigation bar instead, which keeps every Android screenshot the same size.

## Artwork rights

The demo catalog uses fictional movie titles and original artwork in `website/images/fictional/`, and the checked-in captures and compositions show only that artwork. Production search results still use movie information and artwork from TMDB, subject to TMDB's current API terms and the rights of the underlying artwork owners. The product-page header, search art, and Play feature graphic use original vector shapes and typography and contain no movie artwork.
