# Third-party notices

RimWorld Autopilot exists because other people published useful work under open licenses. Thank you.

- **Laya SDK and `convaiinnovations/laya` model weights** — Convai Innovations and contributors, Apache License 2.0. The weights are downloaded from Hugging Face on first use and are not redistributed in this repository.
- **RIMAPI** — Ilya Chichkov / RedEyeDev and contributors, GPL-3.0. The legacy Autopilot fork is based on `dfa4b2909e132081898845d0c4936fcefa86c91c`. The separately labelled 1.7 integration is based on [upstream v1.12.0](https://github.com/IlyaChichkov/RIMAPI/releases/tag/v1.12.0), commit `159b6f5aac2074cd5bcdcdd6424ba325f6266ad8`. See `RIMAPI_UPSTREAM_COMMIT`. The full corresponding 1.7 source and original license are in `vendor/RIMAPI-1.7` and the matching source ZIP attached to the release.
- **Json.NET / Newtonsoft.Json** — James Newton-King and contributors, MIT License. The DLL shipped with the RIMAPI mod is redistributed under the notice in `vendor/RIMAPI/Libraries/Newtonsoft.Json.LICENSE.md`.
- **WatsonWebserver, Caching, IpMatcher, RegexMatcher, Timestamps and UrlMatcher** — Joel Christner and contributors, MIT licenses. The 1.7 mod retains the upstream dependency binaries. Its seven third-party notices (including Json.NET) are in `vendor/RIMAPI-1.7/ThirdParty` and in the distributed mod's `ThirdParty` folder.
- **Harmony for RimWorld** — Andreas Pardeike and contributors. The installer can download the pinned [official Harmony for RimWorld v3.0.4.0 release](https://github.com/pardeike/HarmonyRimWorld/releases/tag/v3.0.4.0) and install its 1.7 runtime and license with the player's approval. Harmony is not redistributed in our installer, repository or ZIPs.
- **Hugging Face Transformers** — Hugging Face and contributors, Apache License 2.0.
- **PyTorch** — PyTorch contributors, BSD-style license.
- **Python** — Python Software Foundation, PSF License.
- **Twemoji country flag graphics** — Twitter, Inc. and other contributors; graphics licensed under CC-BY 4.0. This repository includes the 72 px Russia and United Kingdom flag PNGs from the community-maintained [jdecked/twemoji](https://github.com/jdecked/twemoji) project for the language selector.
- **Inno Setup** — Jordan Russell, Martijn Laan and contributors, Inno Setup License. Used as a build tool for the Windows installer; its compiled setup/uninstall runtime is included in the release installer.

RimWorld is a trademark of Ludeon Studios. This is an unofficial fan experiment and is not affiliated with or endorsed by Ludeon Studios, Convai Innovations, Hugging Face, or the upstream RIMAPI maintainers.
