# Third-party notices

The root [MIT license](LICENSE) applies to TheaterLog's first-party source code.
It does not relicense third-party fonts, icons, movie data, artwork, or trademarks.
Keep the applicable notices when redistributing those components.

## Primer Octicons

The SVG paths in
`.github/extensions/theaterlog-team-load/assets/icons.mjs` include Primer Octicons.
The canvas was adapted from
[Tiny Clips at 39e95915c4751e06d4001bf73da1862d63b014cd](https://github.com/jamesmontemagno/tiny-clips/tree/39e95915c4751e06d4001bf73da1862d63b014cd/.github/extensions/tinyclips-team-load).
The original Octicons revision used by that adaptation is not recorded.
The following notice is retained from the
[upstream Octicons license](https://github.com/primer/octicons/blob/68ec2de8d0ddfcbb7497da01d0b7d98eb5593020/LICENSE).

MIT License

Copyright (c) 2026 GitHub Inc.

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

## Bundled fonts

| Component | Source and applicable notice |
| --- | --- |
| Material Symbols Rounded (outlined and filled static subsets) | [Google Material Design Icons](https://github.com/google/material-design-icons/tree/master/variablefont); [Apache License 2.0](maui/TheaterLog.App/Resources/Fonts/MaterialSymbols-LICENSE.txt). Embedded font copyright notices are retained. The static instancing/subsetting changes are documented in [Android design](docs/android-design.md#fonts-and-icons). |
| Roboto Serif SemiBold (static instance) | [Roboto Serif Project](https://github.com/googlefonts/RobotoSerif); [copyright and SIL Open Font License 1.1](maui/TheaterLog.App/Resources/Fonts/RobotoSerif-OFL.txt). |

These font notices are bundled with the Android application and available in
Settings > Licenses. Historical revisions also contain Font Awesome and Open Sans;
their applicable font licenses and embedded notices are not replaced by MIT.

## The Movie Database (TMDB)

This application uses TMDB and the TMDB APIs but is not endorsed, certified, or
otherwise approved by TMDB.

Movie metadata, poster/backdrop paths, fetched artwork, and screenshots containing
that artwork are not licensed by TheaterLog under MIT. API access and attribution
do not establish permission to redistribute underlying third-party artwork or
grant commercial-use rights. Each operator must obtain their own TMDB credentials
and comply with the current [API terms](https://www.themoviedb.org/api-terms-of-use),
[attribution requirements](https://developer.themoviedb.org/docs/faq), and any
applicable rights-holder permissions.

The approved TMDB wordmark is included solely for attribution, without changes to
its colors or proportions. It is not TheaterLog artwork or an MIT-licensed logo.

- Source: [TMDB Logos & Attribution](https://www.themoviedb.org/about/logos-attribution), "Alt short (blue)".
- File: `ios/App/Assets.xcassets/TMDBLogo.imageset/tmdb_logo.svg`, shared by the iOS and Android apps.
- Original SVG: <https://www.themoviedb.org/assets/v4/logos/v2/blue_short-8e7b30f73a4020692ccca9c88bafe5dcb6f8a62a4c6bc55cd9ba82bb2cd95f6c.svg>
- Retrieved: 2026-11-09.
- SHA-256: `8e7b30f73a4020692ccca9c88bafe5dcb6f8a62a4c6bc55cd9ba82bb2cd95f6c`.

Migrated marketing/store assets are maintained separately. Removing them from
the current tree does not remove older Git copies or establish redistribution
rights for them. Historical artwork rights must be resolved before making the
existing private repository public.

## Dependencies and trademarks

NuGet dependencies and platform/runtime components retain their own licenses.
The font and icon notices above are not an exhaustive transitive dependency
inventory; review the restored packages and native components before distributing
an application.

Third-party product names, logos, and marks remain subject to their owners'
rights. This project does not grant trademark rights or imply endorsement.
