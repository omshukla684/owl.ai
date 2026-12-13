import AppKit
import Foundation
import ScreenCaptureKit

public struct ScreenSnapshot {
    public let pngData: Data
    public let width: Int
    public let height: Int
}

public enum ScreenCaptureService {
    public static func capturePrimaryScreenPng(maxWidth: Int = 1600) async throws -> ScreenSnapshot {
        let cgImage: CGImage
        if #available(macOS 14.0, *) {
            let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: true)
            guard let display = content.displays.first else {
                throw NSError(domain: "OwlAI", code: 1, userInfo: [NSLocalizedDescriptionKey: "No display available."])
            }
            let ownBundleId = Bundle.main.bundleIdentifier
            let excludedApps = content.applications.filter { $0.bundleIdentifier == ownBundleId }
            let filter = SCContentFilter(display: display, excludingApplications: excludedApps, exceptingWindows: [])
            let config = SCStreamConfiguration()
            config.width = display.width
            config.height = display.height
            config.showsCursor = false
            cgImage = try await SCScreenshotManager.captureImage(contentFilter: filter, configuration: config)
        } else {
            guard let legacyImage = CGDisplayCreateImage(CGMainDisplayID()) else {
                throw NSError(domain: "OwlAI", code: 2, userInfo: [NSLocalizedDescriptionKey: "Screen capture failed. Check Screen Recording permissions."])
            }
            cgImage = legacyImage
        }

        let rep = NSBitmapImageRep(cgImage: cgImage)
        let srcW = rep.pixelsWide
        let srcH = rep.pixelsHigh

        let finalRep: NSBitmapImageRep
        let outW: Int
        let outH: Int

        if srcW > maxWidth && maxWidth > 0 {
            let scale = Double(maxWidth) / Double(srcW)
            outW = maxWidth
            outH = max(1, Int(round(Double(srcH) * scale)))

            let scaled = NSImage(size: NSSize(width: outW, height: outH))
            scaled.lockFocus()
            NSGraphicsContext.current?.imageInterpolation = .high
            rep.draw(in: NSRect(x: 0, y: 0, width: outW, height: outH))
            scaled.unlockFocus()

            if let tiff = scaled.tiffRepresentation, let scaledRep = NSBitmapImageRep(data: tiff) {
                finalRep = scaledRep
            } else {
                finalRep = rep
            }
        } else {
            finalRep = rep
            outW = srcW
            outH = srcH
        }

        guard let pngData = finalRep.representation(using: .png, properties: [:]) else {
            throw NSError(domain: "OwlAI", code: 3, userInfo: [NSLocalizedDescriptionKey: "Failed to encode screenshot as PNG."])
        }

        return ScreenSnapshot(pngData: pngData, width: outW, height: outH)
    }
}

