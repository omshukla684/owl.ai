import AppKit
import Carbon

public enum ScreenLayoutHelper {
    /// Divides macOS NSScreen.visibleFrame (origin at bottom-left) into a 3x2 grid (6 zones).
    public static func calculateZoneFrame(visibleFrame: NSRect, zone: ScreenZone, gap: CGFloat = 8) -> NSRect {
        if zone == .free {
            let w = min(860, max(540, visibleFrame.width - 140))
            let h = min(560, max(380, visibleFrame.height - 120))
            let x = visibleFrame.minX + (visibleFrame.width - w) / 2
            let y = visibleFrame.minY + (visibleFrame.height - h) / 2
            return NSRect(x: round(x), y: round(y), width: round(w), height: round(h))
        }

        let index = zone.rawValue - 1 // 0..5
        let col = index % 3
        let row = index / 3           // 0 = top, 1 = bottom

        let cellWidth = max(320, (visibleFrame.width - gap * 4) / 3.0)
        let cellHeight = max(240, (visibleFrame.height - gap * 3) / 2.0)

        let x = visibleFrame.minX + gap + CGFloat(col) * (cellWidth + gap)
        let y: CGFloat = row == 0
            ? visibleFrame.maxY - gap - cellHeight
            : visibleFrame.minY + gap

        return NSRect(x: round(x), y: round(y), width: round(cellWidth), height: round(cellHeight))
    }
}

public enum HotkeyAction: UInt32 {
    case toggleVisibility = 1
    case answerNow = 2
    case toggleListen = 3
    case toggleClickThrough = 4
    case toggleStealth = 5
    case scanScreen = 6
    case zone1 = 11
    case zone2 = 12
    case zone3 = 13
    case zone4 = 14
    case zone5 = 15
    case zone6 = 16
}

@MainActor
public final class StealthWindowController {
    public weak var window: NSWindow?
    private var hotKeyRefs: [EventHotKeyRef?] = []
    private var eventHandlerRef: EventHandlerRef?
    public var onHotkey: ((HotkeyAction) -> Void)?

    public init() {}

    public func configure(window: NSWindow, settings: AppSettings, clickThrough: Bool) {
        self.window = window
        window.isOpaque = false
        window.backgroundColor = .clear
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.styleMask = [.borderless, .resizable, .fullSizeContentView]
        window.isMovableByWindowBackground = true
        window.hasShadow = true
        window.minSize = NSSize(width: 340, height: 250)

        applySettings(settings, clickThrough: clickThrough)
    }

    public func applySettings(_ settings: AppSettings, clickThrough: Bool) {
        NSApp.setActivationPolicy(settings.hideFromDockAndSwitcher ? .accessory : .regular)

        guard let window else { return }
        // NSWindow.SharingType.none excludes the window from Zoom, Meet, Teams, OBS, and Screenshots.
        window.sharingType = settings.excludeFromCapture ? .none : .readOnly
        window.level = settings.alwaysOnTop ? .floating : .normal
        window.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle]
        window.ignoresMouseEvents = clickThrough
        window.alphaValue = CGFloat(min(1.0, max(0.45, settings.windowOpacity)))
    }

    public func verifyCaptureExclusion() -> (isProtected: Bool, description: String) {
        guard let window else {
            return (false, "Window not initialized.")
        }
        if window.sharingType == .none {
            return (true, "NSWindow.sharingType = .none active — hidden from screen sharing & screenshots.")
        }
        return (false, "NSWindow.sharingType = .readOnly (visible in screen share).")
    }

    public func snapToZone(_ zone: ScreenZone) {
        guard let window, let screen = window.screen ?? NSScreen.main else { return }
        let frame = ScreenLayoutHelper.calculateZoneFrame(visibleFrame: screen.visibleFrame, zone: zone)
        window.setFrame(frame, display: true, animate: true)
    }

    public func registerGlobalHotkeys() {
        unregisterGlobalHotkeys()

        var eventType = EventTypeSpec(
            eventClass: OSType(kEventClassKeyboard),
            eventKind: UInt32(kEventHotKeyPressed)
        )

        let selfPtr = Unmanaged.passUnretained(self).toOpaque()
        InstallEventHandler(
            GetApplicationEventTarget(),
            { _, event, userData -> OSStatus in
                guard let userData, let event else { return OSStatus(eventNotHandledErr) }
                var hotKeyID = EventHotKeyID()
                let err = GetEventParameter(
                    event,
                    EventParamName(kEventParamDirectObject),
                    EventParamType(typeEventHotKeyID),
                    nil,
                    MemoryLayout<EventHotKeyID>.size,
                    nil,
                    &hotKeyID
                )
                guard err == noErr, let action = HotkeyAction(rawValue: hotKeyID.id) else {
                    return OSStatus(eventNotHandledErr)
                }
                let controller = Unmanaged<StealthWindowController>.fromOpaque(userData).takeUnretainedValue()
                Task { @MainActor in
                    controller.onHotkey?(action)
                }
                return noErr
            },
            1,
            &eventType,
            selfPtr,
            &eventHandlerRef
        )

        let cmdShift = UInt32(cmdKey | shiftKey)
        let cmdOpt = UInt32(cmdKey | optionKey)

        register(keyCode: UInt32(kVK_ANSI_H), modifiers: cmdShift, action: .toggleVisibility)
        register(keyCode: UInt32(kVK_Space), modifiers: cmdShift, action: .answerNow)
        register(keyCode: UInt32(kVK_ANSI_L), modifiers: cmdShift, action: .toggleListen)
        register(keyCode: UInt32(kVK_ANSI_T), modifiers: cmdShift, action: .toggleClickThrough)
        register(keyCode: UInt32(kVK_ANSI_S), modifiers: cmdShift, action: .toggleStealth)
        register(keyCode: UInt32(kVK_ANSI_A), modifiers: cmdShift, action: .scanScreen)

        let zoneKeyCodes: [UInt32] = [
            UInt32(kVK_ANSI_1), UInt32(kVK_ANSI_2), UInt32(kVK_ANSI_3),
            UInt32(kVK_ANSI_4), UInt32(kVK_ANSI_5), UInt32(kVK_ANSI_6)
        ]
        for (idx, code) in zoneKeyCodes.enumerated() {
            if let action = HotkeyAction(rawValue: UInt32(11 + idx)) {
                register(keyCode: code, modifiers: cmdOpt, action: action)
            }
        }
    }

    public func unregisterGlobalHotkeys() {
        for ref in hotKeyRefs {
            if let ref { UnregisterEventHotKey(ref) }
        }
        hotKeyRefs.removeAll()
        if let eventHandlerRef {
            RemoveEventHandler(eventHandlerRef)
            self.eventHandlerRef = nil
        }
    }

    private func register(keyCode: UInt32, modifiers: UInt32, action: HotkeyAction) {
        let hotKeyID = EventHotKeyID(signature: OSType(0x4F574C41), id: action.rawValue) // 'OWLA'
        var ref: EventHotKeyRef?
        let status = RegisterEventHotKey(keyCode, modifiers, hotKeyID, GetApplicationEventTarget(), 0, &ref)
        if status == noErr {
            hotKeyRefs.append(ref)
        }
    }
}

