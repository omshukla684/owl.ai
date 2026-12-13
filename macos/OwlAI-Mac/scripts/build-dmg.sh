#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
REPO_ROOT="$(cd "$PROJECT_DIR/../.." && pwd)"
OUT_DIR="$REPO_ROOT/dist/macos"
APP_NAME="Owl AI"
APP_BUNDLE="$OUT_DIR/$APP_NAME.app"
DMG_PATH="$OUT_DIR/OwlAI-macOS.dmg"
PKG_PATH="$OUT_DIR/OwlAI-macOS.pkg"

cd "$PROJECT_DIR"
rm -rf "$OUT_DIR"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"

echo "Building Universal macOS binary (arm64 + x86_64)..."
if swift build -c release --arch arm64 --arch x86_64; then
    BIN_PATH="$PROJECT_DIR/.build/apple/Products/Release/OwlAI"
    if [ ! -f "$BIN_PATH" ]; then
        BIN_PATH="$(find "$PROJECT_DIR/.build" -type f -name "OwlAI" -path "*/Release/*" | head -n 1)"
    fi
else
    echo "Universal build unavailable; building for host architecture..."
    swift build -c release
    BIN_PATH="$(swift build -c release --show-bin-path)/OwlAI"
fi

cp "$BIN_PATH" "$APP_BUNDLE/Contents/MacOS/OwlAI"
chmod +x "$APP_BUNDLE/Contents/MacOS/OwlAI"
cp "$PROJECT_DIR/Resources/Info.plist" "$APP_BUNDLE/Contents/Info.plist"

# Generate AppIcon.icns from a crisp programmatic PNG using macOS Python/AppKit or Swift
ICONSET_DIR="$OUT_DIR/AppIcon.iconset"
mkdir -p "$ICONSET_DIR"
swift - "$ICONSET_DIR" <<'SWIFT'
import AppKit
import Foundation

let outDir = CommandLine.arguments[1]
let specs: [(String, Int)] = [
    ("icon_16x16.png", 16), ("icon_16x16@2x.png", 32),
    ("icon_32x32.png", 32), ("icon_32x32@2x.png", 64),
    ("icon_128x128.png", 128), ("icon_128x128@2x.png", 256),
    ("icon_256x256.png", 256), ("icon_256x256@2x.png", 512),
    ("icon_512x512.png", 512), ("icon_512x512@2x.png", 1024)
]

for (name, sz) in specs {
    let s = CGFloat(sz)
    let img = NSImage(size: NSSize(width: s, height: s))
    img.lockFocus()
    let rect = NSRect(x: s * 0.06, y: s * 0.06, width: s * 0.88, height: s * 0.88)
    let path = NSBezierPath(roundedRect: rect, xRadius: s * 0.22, yRadius: s * 0.22)
    NSColor(calibratedRed: 0.06, green: 0.09, blue: 0.16, alpha: 1).setFill()
    path.fill()
    NSColor(calibratedRed: 0.22, green: 0.74, blue: 0.97, alpha: 1).setStroke()
    path.lineWidth = max(1.5, s * 0.055)
    path.stroke()

    let eyeY = s * 0.50
    let eyeR = s * 0.125
    for eyeX in [s * 0.34, s * 0.66] {
        let eye = NSBezierPath(ovalIn: NSRect(x: eyeX - eyeR, y: eyeY - eyeR, width: eyeR * 2, height: eyeR * 2))
        NSColor(calibratedRed: 0.03, green: 0.05, blue: 0.10, alpha: 1).setFill()
        eye.fill()
        NSColor(calibratedRed: 0.22, green: 0.74, blue: 0.97, alpha: 1).setStroke()
        eye.lineWidth = max(1.0, s * 0.05)
        eye.stroke()

        let pupilR = s * 0.05
        let pupil = NSBezierPath(ovalIn: NSRect(x: eyeX - pupilR, y: eyeY - pupilR, width: pupilR * 2, height: pupilR * 2))
        NSColor(calibratedRed: 0.49, green: 0.83, blue: 0.99, alpha: 1).setFill()
        pupil.fill()
    }
    img.unlockFocus()

    if let tiff = img.tiffRepresentation,
       let rep = NSBitmapImageRep(data: tiff),
       let png = rep.representation(using: .png, properties: [:]) {
        try png.write(to: URL(fileURLWithPath: "\(outDir)/\(name)"))
    }
}
SWIFT

iconutil -c icns "$ICONSET_DIR" -o "$APP_BUNDLE/Contents/Resources/AppIcon.icns"
rm -rf "$ICONSET_DIR"

echo "Ad-hoc signing app bundle..."
codesign --force --deep --sign - "$APP_BUNDLE"

echo "Creating DMG installer..."
DMG_STAGE="$OUT_DIR/dmg_stage"
mkdir -p "$DMG_STAGE"
cp -R "$APP_BUNDLE" "$DMG_STAGE/"
ln -s /Applications "$DMG_STAGE/Applications"
for attempt in 1 2 3; do
    if hdiutil create -volname "$APP_NAME" -srcfolder "$DMG_STAGE" -ov -format UDZO "$DMG_PATH"; then
        break
    fi
    if [ "$attempt" -eq 3 ]; then
        echo "hdiutil create failed after 3 attempts" >&2
        exit 1
    fi
    sleep 2
done
rm -rf "$DMG_STAGE"

echo "Creating PKG installer..."
pkgbuild --install-location "/Applications" --component "$APP_BUNDLE" "$PKG_PATH"

echo ""
echo "macOS installers created:"
echo "  App Bundle: $APP_BUNDLE"
echo "  DMG Image:  $DMG_PATH"
echo "  PKG Setup:  $PKG_PATH"

