#!/bin/sh
# Packs a published macOS build into ThixShred.app, a zip (for the update of installed versions) and a disk image
# (for the first installation: drag ThixShred into "Programme").
#
#   scripts/package-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Runs on macOS (iconutil, codesign, ditto, hdiutil). The app has a window and a Dock icon; with "Anwendung ins Tray minimieren"
# (a setting, not Info.plist) it keeps a menu bar icon and is in the Dock only while its window is open.
# Without an Apple Developer ID the app is signed ad hoc (needed on Apple Silicon); Gatekeeper then asks once
# (right click > Öffnen, or System Settings > Privacy & Security). The usage descriptions
# say what the app touches: the disks the person erases (through the helper process, after the password dialog of macOS) and the certificates it saves.
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
major=$(sed -n 's:.*<ThixShredMajor>\(.*\)</ThixShredMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<ThixShredMinor>\(.*\)</ThixShredMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/ThixShred.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/ThixShred"

# App icon from the rendered branding (tools/render-icon.mjs): the macOS variant keeps Apple's margin around the tile.
iconset="$work/ThixShred.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/thixshred-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/thixshred-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/ThixShred.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.thixshred</string>
  <key>CFBundleName</key>
  <string>ThixShred</string>
  <key>CFBundleDisplayName</key>
  <string>ThixShred</string>
  <key>CFBundleExecutable</key>
  <string>ThixShred</string>
  <key>CFBundleIconFile</key>
  <string>ThixShred</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>ThixShred ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.utilities</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
  <key>NSDocumentsFolderUsageDescription</key>
  <string>ThixShred speichert dort deine Löschprotokolle, wenn du den Ordner wählst.</string>
  <key>NSDesktopFolderUsageDescription</key>
  <string>ThixShred speichert dort deine Löschprotokolle, wenn du den Schreibtisch wählst.</string>
  <key>NSDownloadsFolderUsageDescription</key>
  <string>ThixShred speichert dort deine Löschprotokolle, wenn du den Download-Ordner wählst.</string>
  <key>NSRemovableVolumesUsageDescription</key>
  <string>ThixShred zeigt, was auf den Platten liegt, und löscht die, die du auswählst und bestätigst.</string>
</dict>
</plist>
PLIST

# A UUID of its own, before signing: with the one of every .NET program macOS takes the app for another one and never asks for "Lokales Netzwerk" (Apple TN3179).
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/ThixShred" "info.schmoldt.thixshred/$rid"

# Ad-hoc signature: Apple Silicon runs only signed code. A Developer ID signature + notarization can replace it later.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

# Update package (MacAppBundle unpacks it with ditto) and disk image for the first installation.
ditto -c -k --keepParent "$app" "$out/ThixShred-macOS-${arch}.zip"

dmg_root="$work/dmg"
mkdir -p "$dmg_root"
cp -R "$app" "$dmg_root/"
ln -s /Applications "$dmg_root/Programme"
# hdiutil fails now and then with "Resource busy" on the CI runners (Spotlight, a disk image of the run before): try again a few times
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "ThixShred" -srcfolder "$dmg_root" -ov -format UDZO "$out/ThixShred-macOS-${arch}.dmg" >/dev/null; then
    break
  fi
  if [ "$attempt" = 5 ]; then
    echo "hdiutil create failed five times" >&2
    exit 1
  fi
  echo "hdiutil create failed (attempt $attempt), trying again" >&2
  sleep $((attempt * 5))
done

rm -rf "$work"
ls -l "$out"
