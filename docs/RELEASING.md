# Publishing a Windows release

The public installer link is:

`https://github.com/Georgy-hook/rimworld-autopilot/releases/latest/download/RimWorld-Autopilot-Installer.exe`

GitHub looks for that exact asset name on the latest published, non-prerelease release. Keep the filename unchanged for every stable version.

For 0.0.9 the baseline was the published `v0.0.8` and the public `feature/0.0.9`
source. Keep the 1.6 and 1.7 mod directories separate. In addition to the
Windows assets, attach the exact 1.7 mod and matching source ZIPs, their
SHA-256 hashes and the release manifest. Never substitute an older Windows
installer or the stock upstream mod. Start with the
[documentation index](README.md) and current module/audit reports.
[0.0.6 release readiness](RELEASE_READINESS_0.0.6.md) is historical evidence.
Before tagging, close applicable regression gates with offline tests and
separately authorized live RimWorld checks. API acceptance is not completed work;
offline ending-chain tests do not establish an autonomous victory.

1. Update `VERSION` and release notes. GUI entry points, source install and packaging read this single product version; the RIMAPI assembly has its own version. Build `vendor/RIMAPI/Source/RIMAPI/RimApi.csproj` with `Release-1.6`, `-p:DebugType=None` and `-p:DebugSymbols=false` for a legacy distribution. For 1.7 use [BUILD.txt](../vendor/RIMAPI-1.7/BUILD.txt). Check the source revision, actual DLL SHA-256 and package membership for each version. Tag the final distributable commit only after release approval.
2. From the immutable final commit run `Build-GUI.ps1 -InnoInspector <path>` with the pinned `requirements-build.txt` installed. It builds a versioned Setup EXE, a fixed-name `RimWorld-Autopilot-Installer.exe`, and the ZIP in an empty output directory (default `dist/release-assets`). The builder extracts the installer and compares each member with the intended runtime payload; it does not execute setup. The ZIP includes the mod source. The fixed-name file must be a byte-for-byte copy of the **full Inno Setup installer**, not the smaller post-install assistant.
3. Create a **draft** GitHub release for the tag. Upload both installers, the ZIP, and any other release assets to the draft. Compare the assets' SHA-256 digests with the local files.
4. Publish the release as **Latest** only after the fixed-name installer is present. Test the permanent URL with a HEAD request; it should return `200`, `application/octet-stream`, and the installer's byte length.

Publishing from a draft avoids a period when `/releases/latest` points at a new version whose fixed-name installer has not yet been uploaded. Prereleases use their own links and do not replace this stable installer URL.

`Build-GUI.ps1` passes `/DAppVersion=<VERSION>` to Inno Setup and embeds the
same VERSION resource in both frozen GUI programs. Direct ISCC invocations must
supply that definition as described in the
[official preprocessor command-line reference](https://jrsoftware.org/ishelp/topic_isppcc.htm).
