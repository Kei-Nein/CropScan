# CropScan

A Windows program that cuts scanned pages into separate photos, turns them the right way up, and lets you tag who is in them.

## Download

1. [Download CropScan](https://github.com/Kei-Nein/CropScan/archive/refs/heads/main.zip) (a zip of about 36 MB).
2. Extract the whole zip and run `CropScan.exe`. Keep the `models` folder next to it.

It needs 64-bit Windows 10 or 11, and there is nothing to install. The program isn't code-signed, so Windows may warn you the first time you run it.

## What it does

- **Scanning.** Pick a scanner and set the mode (photo or document), source, size up to the full tray, image type, resolution, rotation and skew correction. Preview first and drag to scan only part of the glass. Photo scans are cropped, rotated and saved as separate photos, then shown so you can fix them, delete the scan or scan the next page; the original scan is kept. Documents are saved as PDF or pictures. The scan button on the scanner works too: click **Set up the scanner's button** on the Scan tab once, and a press starts a scan, opening CropScan if needed. It works with scanners that have a Windows (WIA) driver.
- **Automatic cropping.** Finds each photo on a scan, straightens it and saves it as its own file. Sliders control how much it splits and trims.
- **No white borders.** Trims white print borders and the corner holders used in albums. This is on by default, and one button does it for photos you've already cropped.
- **Automatic rotation.** Uses faces to work out which way is up. Photos without a clear face stay as scanned and are marked for checking.
- **Manual fixes.** Rotate in 90° steps, straighten, redraw a crop, or draw several boxes on one scan to save each as its own photo. Delete photos you don't want; the original scan stays.
- **Duplicates.** Finds photos scanned more than once, even sideways or upside down, and shows them side by side so you can choose which to keep. Nothing is deleted automatically.
- **Face matching.** Name a face once and strong matches in other photos get the name. Less certain matches wait for your yes or no.
- **Tags.** Add people, a place, a year or date, and notes. Reviewing, cropping and tagging all happen in one tab. They are written into the JPEG files as standard XMP and EXIF metadata.

CropScan opens the last scans folder when it starts. Everything runs on your PC. The program doesn't upload your photos, and it never changes the original scans.

## Known limits

- Album pages and faded black-and-white prints are the hardest: photos can end up sharing a box or be split. Prints on black album pages often need boxes drawn by hand.
- Some scanners offer lower resolutions through Windows than in the maker's own program. Document feeders haven't been tested.
- Orange marks photos worth checking, but a wrong crop can still show green.
- Face matching can confuse relatives and babies, so check the names it fills in.

## Build it yourself

The C# compiler that comes with Windows is enough:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
```

## Licence

CropScan is open source under the [MIT licence](LICENSE). The two face models in `models` come from the [OpenCV Zoo](https://github.com/opencv/opencv_zoo) and keep their own licences: YuNet (face detection) is [MIT](models/LICENSE-YuNet-MIT.txt) and SFace (face recognition) is [Apache 2.0](models/LICENSE-SFace-Apache-2.0.txt).

Written with [Claude Code](https://claude.com/claude-code).
