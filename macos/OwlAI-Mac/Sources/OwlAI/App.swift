import AppKit
import SwiftUI

@main
struct OwlAIMacApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var appDelegate

    var body: some Scene {
        Settings {
            EmptyView()
        }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var window: NSWindow?
    private let viewModel = OwlAIViewModel()

    func applicationDidFinishLaunching(_ notification: Notification) {
        let contentView = ContentView(vm: viewModel)
        let hosting = NSHostingController(rootView: contentView)

        let screenFrame = NSScreen.main?.visibleFrame ?? NSRect(x: 100, y: 100, width: 1280, height: 800)
        let initialFrame = ScreenLayoutHelper.calculateZoneFrame(visibleFrame: screenFrame, zone: viewModel.settings.screenZone)

        let win = NSWindow(
            contentRect: initialFrame,
            styleMask: [.borderless, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        win.contentViewController = hosting
        win.makeKeyAndOrderFront(nil)

        viewModel.attachWindow(win)
        self.window = win
    }

    func applicationWillTerminate(_ notification: Notification) {
        viewModel.cleanup()
    }
}

