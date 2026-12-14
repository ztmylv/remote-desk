import Foundation

// MARK: - Mobile Keyboard Panel Tabs & Modifiers

/// Tabs displayed in the mobile PC shortcut & function keyboard panel.
public enum MobileKeyboardPanelTab: String, CaseIterable, Identifiable, Sendable {
    case combos = "combos"
    case functionKeys = "functionKeys"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .combos: return "常用组合"
        case .functionKeys: return "功能键"
        }
    }
}

/// Bitmask of PC modifier keys for shortcut combos and sticky modifier toggles.
public struct MobileKeyModifiers: OptionSet, Hashable, Sendable {
    public let rawValue: UInt8

    public init(rawValue: UInt8) {
        self.rawValue = rawValue
    }

    public static let ctrl  = MobileKeyModifiers(rawValue: 1 << 0)
    public static let alt   = MobileKeyModifiers(rawValue: 1 << 1)
    public static let shift = MobileKeyModifiers(rawValue: 1 << 2)
    public static let win   = MobileKeyModifiers(rawValue: 1 << 3)

    /// Ordered modifier descriptors used to press in deterministic order and release in reverse order.
    public var orderedModifierSpecs: [(flag: MobileKeyModifiers, vkCode: Int, moonlightMask: UInt8, isExtended: Bool)] {
        var specs: [(MobileKeyModifiers, Int, UInt8, Bool)] = []
        if contains(.ctrl) {
            specs.append((.ctrl, SessionInputPolicy.vkLControl, SessionInputPolicy.modMaskCtrl, false))
        }
        if contains(.alt) {
            specs.append((.alt, SessionInputPolicy.vkLMenu, SessionInputPolicy.modMaskAlt, false))
        }
        if contains(.shift) {
            specs.append((.shift, SessionInputPolicy.vkLShift, SessionInputPolicy.modMaskShift, false))
        }
        if contains(.win) {
            specs.append((.win, SessionInputPolicy.vkLWin, SessionInputPolicy.modMaskMeta, true))
        }
        return specs
    }

    /// Moonlight modifier bitmask matching `SessionInputPolicy.modMask*` (without extended bit).
    public var moonlightMask: UInt8 {
        var mask: UInt8 = 0
        if contains(.shift) { mask |= SessionInputPolicy.modMaskShift }
        if contains(.ctrl)  { mask |= SessionInputPolicy.modMaskCtrl }
        if contains(.alt)   { mask |= SessionInputPolicy.modMaskAlt }
        if contains(.win)   { mask |= SessionInputPolicy.modMaskMeta }
        return mask
    }

    /// Signed `Int8` representation for `rd_input_key_event`.
    public var moonlightModifierByte: Int8 {
        Int8(bitPattern: moonlightMask)
    }

    /// Human-readable active modifier tokens in canonical PC shortcut order.
    public var displayTokens: [String] {
        var tokens: [String] = []
        if contains(.ctrl)  { tokens.append("Ctrl") }
        if contains(.alt)   { tokens.append("Alt") }
        if contains(.shift) { tokens.append("Shift") }
        if contains(.win)   { tokens.append("Win") }
        return tokens
    }

    /// Formatted modifier summary (e.g. `"Ctrl+Shift"`), or empty string when none active.
    public var summaryText: String {
        displayTokens.joined(separator: "+")
    }
}

// MARK: - Catalog Models

/// Logical sections inside Tab 1 (`常用组合`).
public enum MobileComboSection: String, CaseIterable, Identifiable, Sendable {
    case editing = "editing"
    case windowAndSystem = "windowAndSystem"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .editing: return "编辑效率"
        case .windowAndSystem: return "窗口与系统"
        }
    }
}

/// Logical groups inside Tab 2 (`功能键`).
public enum MobileFunctionKeyCategory: String, CaseIterable, Identifiable, Sendable {
    case navigationAndSystem = "navigationAndSystem"
    case arrows = "arrows"
    case fKeys = "fKeys"

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .navigationAndSystem: return "系统与编辑"
        case .arrows: return "方向键"
        case .fKeys: return "F1 - F12"
        }
    }
}

/// Descriptor for a preset PC shortcut combination in Tab 1 (`常用组合`).
public struct MobileKeyComboDescriptor: Identifiable, Equatable, Sendable {
    public let id: String
    public let section: MobileComboSection
    public let label: String
    public let keycapSubtitle: String
    public let modifiers: MobileKeyModifiers
    public let vkCode: Int16
    public let isExtended: Bool
    /// Optional `StreamCoreBridge.hotkey*` native hotkey ID (`rd_input_send_hotkey`).
    public let nativeHotkeyId: Int32?

    public init(
        id: String,
        section: MobileComboSection,
        label: String,
        keycapSubtitle: String,
        modifiers: MobileKeyModifiers,
        vkCode: Int16,
        isExtended: Bool = false,
        nativeHotkeyId: Int32? = nil
    ) {
        self.id = id
        self.section = section
        self.label = label
        self.keycapSubtitle = keycapSubtitle
        self.modifiers = modifiers
        self.vkCode = vkCode
        self.isExtended = isExtended
        self.nativeHotkeyId = nativeHotkeyId
    }
}

/// Descriptor for an individual PC function / navigation / arrow key in Tab 2 (`功能键`).
public struct MobileFunctionKeyDescriptor: Identifiable, Equatable, Sendable {
    public let id: String
    public let category: MobileFunctionKeyCategory
    public let label: String
    public let keycapSubtitle: String?
    public let vkCode: Int16
    public let isExtended: Bool

    public init(
        id: String,
        category: MobileFunctionKeyCategory,
        label: String,
        keycapSubtitle: String? = nil,
        vkCode: Int16,
        isExtended: Bool = false
    ) {
        self.id = id
        self.category = category
        self.label = label
        self.keycapSubtitle = keycapSubtitle
        self.vkCode = vkCode
        self.isExtended = isExtended
    }
}

/// Single atomic `rd_input_key_event` step generated by `MobileKeyboardPanelPolicy.buildKeyComboSteps`.
public struct KeyEventStep: Equatable, Sendable {
    public let moonlightKeyCode: Int16
    public let keyAction: Int8
    public let modifiers: Int8

    public init(moonlightKeyCode: Int16, keyAction: Int8, modifiers: Int8) {
        self.moonlightKeyCode = moonlightKeyCode
        self.keyAction = keyAction
        self.modifiers = modifiers
    }

    public var isKeyDown: Bool {
        keyAction == StreamCoreBridge.keyDown
    }

    public var isKeyUp: Bool {
        keyAction == StreamCoreBridge.keyUp
    }

    public var rawVkCode: Int16 {
        Int16(UInt16(bitPattern: moonlightKeyCode) & 0xFF)
    }

    public var modifierMask: UInt8 {
        UInt8(bitPattern: modifiers)
    }
}

/// Resolved execution plan for tapping a combo descriptor with optional active sticky modifiers.
public enum MobileKeyComboDispatchPlan: Equatable, Sendable {
    case nativeHotkey(Int32)
    case keySteps([KeyEventStep])
}

// MARK: - Mobile Keyboard Panel Policy & Key-Combo Engine

/// Pure-Swift catalog and balanced key-combo synthesis engine for the UU远程-style
/// mobile PC shortcut & function keyboard panel. Intentionally UIKit-free so it compiles
/// and tests natively via `swift test` on macOS as well as on iOS.
public enum MobileKeyboardPanelPolicy {
    // MARK: - Windows Virtual-Key Constants

    public static let vkBackspace: Int16 = 0x08
    public static let vkTab: Int16       = 0x09
    public static let vkReturn: Int16    = 0x0D
    public static let vkCapsLock: Int16  = 0x14
    public static let vkEscape: Int16    = 0x1B
    public static let vkSpace: Int16     = 0x20
    public static let vkPageUp: Int16    = 0x21
    public static let vkPageDown: Int16  = 0x22
    public static let vkEnd: Int16       = 0x23
    public static let vkHome: Int16      = 0x24
    public static let vkLeft: Int16      = 0x25
    public static let vkUp: Int16        = 0x26
    public static let vkRight: Int16     = 0x27
    public static let vkDown: Int16      = 0x28
    public static let vkSnapshot: Int16  = 0x2C
    public static let vkInsert: Int16    = 0x2D
    public static let vkDelete: Int16    = 0x2E
    public static let vkApps: Int16      = 0x5D

    public static let vkA: Int16 = 0x41
    public static let vkC: Int16 = 0x43
    public static let vkD: Int16 = 0x44
    public static let vkE: Int16 = 0x45
    public static let vkF: Int16 = 0x46
    public static let vkL: Int16 = 0x4C
    public static let vkR: Int16 = 0x52
    public static let vkS: Int16 = 0x53
    public static let vkT: Int16 = 0x54
    public static let vkV: Int16 = 0x56
    public static let vkW: Int16 = 0x57
    public static let vkX: Int16 = 0x58
    public static let vkY: Int16 = 0x59
    public static let vkZ: Int16 = 0x5A

    public static let vkF1: Int16  = 0x70
    public static let vkF4: Int16  = 0x73
    public static let vkF12: Int16 = 0x7B

    // MARK: - Tab 1: 常用组合 Catalog

    public static let editingCombos: [MobileKeyComboDescriptor] = [
        MobileKeyComboDescriptor(id: "copy", section: .editing, label: "复制", keycapSubtitle: "Ctrl+C", modifiers: .ctrl, vkCode: vkC),
        MobileKeyComboDescriptor(id: "paste", section: .editing, label: "粘贴", keycapSubtitle: "Ctrl+V", modifiers: .ctrl, vkCode: vkV),
        MobileKeyComboDescriptor(id: "cut", section: .editing, label: "剪切", keycapSubtitle: "Ctrl+X", modifiers: .ctrl, vkCode: vkX),
        MobileKeyComboDescriptor(id: "select_all", section: .editing, label: "全选", keycapSubtitle: "Ctrl+A", modifiers: .ctrl, vkCode: vkA),
        MobileKeyComboDescriptor(id: "undo", section: .editing, label: "撤销", keycapSubtitle: "Ctrl+Z", modifiers: .ctrl, vkCode: vkZ),
        MobileKeyComboDescriptor(id: "redo", section: .editing, label: "重做", keycapSubtitle: "Ctrl+Y", modifiers: .ctrl, vkCode: vkY),
        MobileKeyComboDescriptor(id: "save", section: .editing, label: "保存", keycapSubtitle: "Ctrl+S", modifiers: .ctrl, vkCode: vkS),
        MobileKeyComboDescriptor(id: "find", section: .editing, label: "查找", keycapSubtitle: "Ctrl+F", modifiers: .ctrl, vkCode: vkF),
        MobileKeyComboDescriptor(id: "new_tab", section: .editing, label: "新建标签", keycapSubtitle: "Ctrl+T", modifiers: .ctrl, vkCode: vkT),
        MobileKeyComboDescriptor(id: "close_tab", section: .editing, label: "关闭标签", keycapSubtitle: "Ctrl+W", modifiers: .ctrl, vkCode: vkW),
        MobileKeyComboDescriptor(id: "reopen_tab", section: .editing, label: "恢复标签", keycapSubtitle: "Ctrl+Shift+T", modifiers: [.ctrl, .shift], vkCode: vkT),
        MobileKeyComboDescriptor(id: "switch_ime", section: .editing, label: "切换输入法", keycapSubtitle: "Win+Space", modifiers: .win, vkCode: vkSpace),
    ]

    public static let windowAndSystemCombos: [MobileKeyComboDescriptor] = [
        MobileKeyComboDescriptor(
            id: "alt_tab",
            section: .windowAndSystem,
            label: "切换窗口",
            keycapSubtitle: "Alt+Tab",
            modifiers: .alt,
            vkCode: vkTab,
            nativeHotkeyId: StreamCoreBridge.hotkeyAltTab
        ),
        MobileKeyComboDescriptor(
            id: "alt_f4",
            section: .windowAndSystem,
            label: "关闭窗口",
            keycapSubtitle: "Alt+F4",
            modifiers: .alt,
            vkCode: vkF4
        ),
        MobileKeyComboDescriptor(
            id: "win_d",
            section: .windowAndSystem,
            label: "显示桌面",
            keycapSubtitle: "Win+D",
            modifiers: .win,
            vkCode: vkD,
            nativeHotkeyId: StreamCoreBridge.hotkeyWinD
        ),
        MobileKeyComboDescriptor(
            id: "win_tab",
            section: .windowAndSystem,
            label: "任务视图",
            keycapSubtitle: "Win+Tab",
            modifiers: .win,
            vkCode: vkTab
        ),
        MobileKeyComboDescriptor(
            id: "win_e",
            section: .windowAndSystem,
            label: "资源管理器",
            keycapSubtitle: "Win+E",
            modifiers: .win,
            vkCode: vkE
        ),
        MobileKeyComboDescriptor(
            id: "win_r",
            section: .windowAndSystem,
            label: "运行",
            keycapSubtitle: "Win+R",
            modifiers: .win,
            vkCode: vkR
        ),
        MobileKeyComboDescriptor(
            id: "win_shift_s",
            section: .windowAndSystem,
            label: "区域截屏",
            keycapSubtitle: "Win+Shift+S",
            modifiers: [.win, .shift],
            vkCode: vkS
        ),
        MobileKeyComboDescriptor(
            id: "ctrl_shift_esc",
            section: .windowAndSystem,
            label: "任务管理器",
            keycapSubtitle: "Ctrl+Shift+Esc",
            modifiers: [.ctrl, .shift],
            vkCode: vkEscape,
            nativeHotkeyId: StreamCoreBridge.hotkeyCtrlShiftEsc
        ),
        MobileKeyComboDescriptor(
            id: "win_l",
            section: .windowAndSystem,
            label: "锁屏",
            keycapSubtitle: "Win+L",
            modifiers: .win,
            vkCode: vkL,
            nativeHotkeyId: StreamCoreBridge.hotkeyWinL
        ),
        MobileKeyComboDescriptor(
            id: "ctrl_alt_del",
            section: .windowAndSystem,
            label: "安全选项",
            keycapSubtitle: "Ctrl+Alt+Del",
            modifiers: [.ctrl, .alt],
            vkCode: vkDelete,
            isExtended: true,
            nativeHotkeyId: StreamCoreBridge.hotkeyCtrlAltDel
        ),
    ]

    public static var allCombos: [MobileKeyComboDescriptor] {
        editingCombos + windowAndSystemCombos
    }

    public static func combos(in section: MobileComboSection) -> [MobileKeyComboDescriptor] {
        switch section {
        case .editing: return editingCombos
        case .windowAndSystem: return windowAndSystemCombos
        }
    }

    // MARK: - Tab 2: 功能键 Catalog

    public static let navigationAndSystemKeys: [MobileFunctionKeyDescriptor] = [
        MobileFunctionKeyDescriptor(id: "esc", category: .navigationAndSystem, label: "Esc", vkCode: vkEscape, isExtended: false),
        MobileFunctionKeyDescriptor(id: "tab", category: .navigationAndSystem, label: "Tab", vkCode: vkTab, isExtended: false),
        MobileFunctionKeyDescriptor(id: "caps", category: .navigationAndSystem, label: "Caps", vkCode: vkCapsLock, isExtended: false),
        MobileFunctionKeyDescriptor(id: "ins", category: .navigationAndSystem, label: "Ins", vkCode: vkInsert, isExtended: true),
        MobileFunctionKeyDescriptor(id: "del", category: .navigationAndSystem, label: "Del", vkCode: vkDelete, isExtended: true),
        MobileFunctionKeyDescriptor(id: "prtsc", category: .navigationAndSystem, label: "PrtSc", vkCode: vkSnapshot, isExtended: true),
        MobileFunctionKeyDescriptor(id: "home", category: .navigationAndSystem, label: "Home", vkCode: vkHome, isExtended: true),
        MobileFunctionKeyDescriptor(id: "end", category: .navigationAndSystem, label: "End", vkCode: vkEnd, isExtended: true),
        MobileFunctionKeyDescriptor(id: "pgup", category: .navigationAndSystem, label: "PgUp", vkCode: vkPageUp, isExtended: true),
        MobileFunctionKeyDescriptor(id: "pgdn", category: .navigationAndSystem, label: "PgDn", vkCode: vkPageDown, isExtended: true),
        MobileFunctionKeyDescriptor(id: "menu", category: .navigationAndSystem, label: "Menu", vkCode: vkApps, isExtended: true),
        MobileFunctionKeyDescriptor(id: "space", category: .navigationAndSystem, label: "空格", keycapSubtitle: "Space", vkCode: vkSpace, isExtended: false),
        MobileFunctionKeyDescriptor(id: "backspace", category: .navigationAndSystem, label: "退格", keycapSubtitle: "Bksp", vkCode: vkBackspace, isExtended: false),
        MobileFunctionKeyDescriptor(id: "enter", category: .navigationAndSystem, label: "回车", keycapSubtitle: "Enter", vkCode: vkReturn, isExtended: false),
    ]

    /// System & navigation keys excluding the 3 primary editing keys (`空格`, `退格`, `回车`) for compact grid rows.
    public static var compactSystemAndNavKeys: [MobileFunctionKeyDescriptor] {
        navigationAndSystemKeys.filter { !["space", "backspace", "enter"].contains($0.id) }
    }

    /// Primary editing keys (`空格`, `退格`, `回车`) arranged in a dedicated action row.
    public static var primaryEditingKeys: [MobileFunctionKeyDescriptor] {
        navigationAndSystemKeys.filter { ["space", "backspace", "enter"].contains($0.id) }
    }

    public static let arrowUpKey    = MobileFunctionKeyDescriptor(id: "arrow_up", category: .arrows, label: "↑", vkCode: vkUp, isExtended: true)
    public static let arrowDownKey  = MobileFunctionKeyDescriptor(id: "arrow_down", category: .arrows, label: "↓", vkCode: vkDown, isExtended: true)
    public static let arrowLeftKey  = MobileFunctionKeyDescriptor(id: "arrow_left", category: .arrows, label: "←", vkCode: vkLeft, isExtended: true)
    public static let arrowRightKey = MobileFunctionKeyDescriptor(id: "arrow_right", category: .arrows, label: "→", vkCode: vkRight, isExtended: true)

    public static let arrowKeys: [MobileFunctionKeyDescriptor] = [
        arrowUpKey,
        arrowDownKey,
        arrowLeftKey,
        arrowRightKey,
    ]

    public static let fKeys: [MobileFunctionKeyDescriptor] = (1...12).map { index in
        MobileFunctionKeyDescriptor(
            id: "f\(index)",
            category: .fKeys,
            label: "F\(index)",
            vkCode: Int16(Int(vkF1) + index - 1),
            isExtended: false
        )
    }

    public static var allFunctionKeys: [MobileFunctionKeyDescriptor] {
        navigationAndSystemKeys + arrowKeys + fKeys
    }

    // MARK: - Balanced Key-Combo Step Synthesis

    /// Resolves whether a combo should dispatch via native `rd_input_send_hotkey` or synthesized key steps.
    /// Native hotkey IDs are preserved whenever no additional sticky modifiers extend the combo.
    public static func resolveDispatchPlan(
        for combo: MobileKeyComboDescriptor,
        extraModifiers: MobileKeyModifiers = []
    ) -> MobileKeyComboDispatchPlan {
        let combined = combo.modifiers.union(extraModifiers)
        if let nativeId = combo.nativeHotkeyId, combined == combo.modifiers {
            return .nativeHotkey(nativeId)
        }
        return .keySteps(
            buildKeyComboSteps(
                vkCode: combo.vkCode,
                isExtended: combo.isExtended,
                modifiers: combined
            )
        )
    }

    /// Builds a balanced sequence of Moonlight `KeyEventStep`s:
    /// 1. Modifier `KEY_DOWN` steps in canonical order (`Ctrl` -> `Alt` -> `Shift` -> `Win`),
    ///    progressively updating active modifier bits (and setting `modMaskExtended` for `Win`).
    /// 2. Target key `KEY_DOWN` and `KEY_UP` with all active modifiers + optional `modMaskExtended`.
    /// 3. Modifier `KEY_UP` steps in exact reverse order (`Win` -> `Shift` -> `Alt` -> `Ctrl`),
    ///    progressively clearing active modifier bits so the final release always leaves mask `0`.
    public static func buildKeyComboSteps(
        vkCode: Int16,
        isExtended: Bool = false,
        modifiers: MobileKeyModifiers = []
    ) -> [KeyEventStep] {
        // Guard against duplicate press if target VK itself is one of the requested modifier keys.
        let targetVkInt = Int(vkCode) & 0xFF
        let filteredSpecs = modifiers.orderedModifierSpecs.filter { spec in
            !matchesModifierFamily(targetVk: targetVkInt, modifierFlag: spec.flag)
        }

        var steps: [KeyEventStep] = []
        steps.reserveCapacity(filteredSpecs.count * 2 + 2)

        var activeMask: UInt8 = 0

        // 1. Modifier KEY_DOWN in canonical order
        for spec in filteredSpecs {
            activeMask |= spec.moonlightMask
            let stepMask = activeMask | (spec.isExtended ? SessionInputPolicy.modMaskExtended : 0)
            steps.append(
                KeyEventStep(
                    moonlightKeyCode: SessionInputPolicy.toMoonlightKeyCode(spec.vkCode),
                    keyAction: StreamCoreBridge.keyDown,
                    modifiers: Int8(bitPattern: stepMask)
                )
            )
        }

        // 2. Target KEY_DOWN -> KEY_UP
        let targetMoonlightCode = SessionInputPolicy.toMoonlightKeyCode(targetVkInt)
        let targetMask = activeMask | (isExtended ? SessionInputPolicy.modMaskExtended : 0)
        steps.append(
            KeyEventStep(
                moonlightKeyCode: targetMoonlightCode,
                keyAction: StreamCoreBridge.keyDown,
                modifiers: Int8(bitPattern: targetMask)
            )
        )
        steps.append(
            KeyEventStep(
                moonlightKeyCode: targetMoonlightCode,
                keyAction: StreamCoreBridge.keyUp,
                modifiers: Int8(bitPattern: targetMask)
            )
        )

        // 3. Modifier KEY_UP in exact reverse order
        for spec in filteredSpecs.reversed() {
            activeMask &= ~spec.moonlightMask
            steps.append(
                KeyEventStep(
                    moonlightKeyCode: SessionInputPolicy.toMoonlightKeyCode(spec.vkCode),
                    keyAction: StreamCoreBridge.keyUp,
                    modifiers: Int8(bitPattern: activeMask)
                )
            )
        }

        return steps
    }

    /// Convenience overload for a `MobileKeyComboDescriptor` with optional extra sticky modifiers.
    public static func buildKeyComboSteps(
        for combo: MobileKeyComboDescriptor,
        extraModifiers: MobileKeyModifiers = []
    ) -> [KeyEventStep] {
        buildKeyComboSteps(
            vkCode: combo.vkCode,
            isExtended: combo.isExtended,
            modifiers: combo.modifiers.union(extraModifiers)
        )
    }

    /// Convenience overload for a `MobileFunctionKeyDescriptor` combined with active sticky modifiers.
    public static func buildKeyComboSteps(
        for key: MobileFunctionKeyDescriptor,
        modifiers: MobileKeyModifiers = []
    ) -> [KeyEventStep] {
        buildKeyComboSteps(
            vkCode: key.vkCode,
            isExtended: key.isExtended,
            modifiers: modifiers
        )
    }

    // MARK: - Private Helpers

    private static func matchesModifierFamily(targetVk: Int, modifierFlag: MobileKeyModifiers) -> Bool {
        switch modifierFlag {
        case .ctrl:
            return targetVk == SessionInputPolicy.vkControl
                || targetVk == SessionInputPolicy.vkLControl
                || targetVk == SessionInputPolicy.vkRControl
        case .alt:
            return targetVk == SessionInputPolicy.vkMenu
                || targetVk == SessionInputPolicy.vkLMenu
                || targetVk == SessionInputPolicy.vkRMenu
        case .shift:
            return targetVk == SessionInputPolicy.vkShift
                || targetVk == SessionInputPolicy.vkLShift
                || targetVk == SessionInputPolicy.vkRShift
        case .win:
            return targetVk == SessionInputPolicy.vkLWin
                || targetVk == SessionInputPolicy.vkRWin
        default:
            return false
        }
    }
}
