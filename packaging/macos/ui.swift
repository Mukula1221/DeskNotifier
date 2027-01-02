// 用 macOS 的輔助使用功能操作 Desk Notifier 的視窗，給 try.sh、try-update.sh、try-uninstall.sh 和 try-open.sh 用。選單列和通知中心在 ui.applescript。
// 不用 AppleScript：它一個元件要分好幾次問，讀一次「插件」畫面要一分多鐘。這裡一個元件只問一次。
// windows：主視窗的標題。close：按視窗左上角的關閉。dump：列出每個視窗裡的東西。press <名稱>：按下那個名稱的按鈕或選項，小視窗開著時先找最前面的視窗。
// press-last <名稱>：左側選單也有同樣名稱時，按頁面上的那一個。
import AppKit
import ApplicationServices

struct Part {
    let role: String
    let name: String
    let value: String
    let children: [AXUIElement]
}

func stop(_ message: String) -> Never {
    print(message)
    exit(1)
}

// 程式正在忙的時候會說沒辦法回答，等一下再問
func ask(_ question: () -> AXError) -> AXError {
    var answer = question()
    for _ in 0..<5 where answer == .cannotComplete {
        usleep(200_000)
        answer = question()
    }
    return answer
}

func read(_ element: AXUIElement) -> Part {
    let wanted = [kAXRoleAttribute, kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute, kAXRoleDescriptionAttribute, kAXChildrenAttribute] as CFArray
    var found: CFArray?
    _ = ask { AXUIElementCopyMultipleAttributeValues(element, wanted, AXCopyMultipleAttributeOptions(rawValue: 0), &found) }
    let values = (found as? [AnyObject]) ?? []
    func text(_ index: Int) -> String { index < values.count ? (values[index] as? String) ?? "" : "" }

    // 文字的內容放在 AXValue，沒有名稱。什麼都沒有的寫是哪一種元件，例如「群組」
    let role = text(0)
    let names = [text(1), role == kAXStaticTextRole ? text(3) : "", text(2), text(4)]
    return Part(
        role: role, name: names.first { !$0.isEmpty } ?? "", value: text(3),
        children: values.count > 5 ? (values[5] as? [AXUIElement]) ?? [] : [])
}

func openWindows(_ app: AXUIElement) -> [AXUIElement] {
    var found: CFTypeRef?
    let answer = ask { AXUIElementCopyAttributeValue(app, kAXWindowsAttribute as CFString, &found) }
    switch answer {
    case .success: return (found as? [AXUIElement]) ?? []
    case .noValue: return []
    default: stop("讀不到視窗，AXError \(answer.rawValue)")
    }
}

func list(_ element: AXUIElement, _ padding: String) {
    let part = read(element)
    print("\(padding)\(part.name) | \(part.role)" + (part.role == kAXTextFieldRole ? " | \(part.value)" : ""))
    for child in part.children { list(child, padding + "  ") }
}

func buttons(_ element: AXUIElement, called name: String, firstOnly: Bool) -> [AXUIElement] {
    let part = read(element)
    if [kAXButtonRole, kAXRadioButtonRole, kAXCheckBoxRole].contains(part.role) && part.name == name { return [element] }
    var found: [AXUIElement] = []
    for child in part.children {
        found += buttons(child, called: name, firstOnly: firstOnly)
        if firstOnly && !found.isEmpty { break }
    }
    return found
}

func center(_ element: AXUIElement) -> CGPoint? {
    var position: CFTypeRef?
    var size: CFTypeRef?
    guard AXUIElementCopyAttributeValue(element, kAXPositionAttribute as CFString, &position) == .success,
          AXUIElementCopyAttributeValue(element, kAXSizeAttribute as CFString, &size) == .success else { return nil }
    var corner = CGPoint.zero
    var area = CGSize.zero
    AXValueGetValue(position as! AXValue, .cgPoint, &corner)
    AXValueGetValue(size as! AXValue, .cgSize, &area)
    return CGPoint(x: corner.x + area.width / 2, y: corner.y + area.height / 2)
}

// 有的選項沒有「按下」這個動作，用滑鼠點
func press(_ element: AXUIElement, _ name: String) -> String {
    let answer = AXUIElementPerformAction(element, kAXPressAction as CFString)
    // 按了之後程式馬上忙起來或重新啟動，來不及回答，但是已經按了
    if answer == .success || answer == .cannotComplete { return "按了 \(name)" }
    guard answer == .actionUnsupported || answer == .failure, let place = center(element) else { stop("按不了「\(name)」，AXError \(answer.rawValue)") }
    for type in [CGEventType.leftMouseDown, .leftMouseUp] {
        CGEvent(mouseEventSource: nil, mouseType: type, mouseCursorPosition: place, mouseButton: .left)?.post(tap: .cghidEventTap)
        usleep(50_000)
    }
    return "點了 \(name)"
}

let arguments = Array(CommandLine.arguments.dropFirst())
let mode = arguments.first ?? ""
guard AXIsProcessTrusted() else { stop("macOS 沒有允許這個工具讀畫面") }
// 移除程式是複製到暫存資料夾的同一支程式，識別名稱一樣，用位置分。設了 TRY_REMOVAL 就操作移除程式
let wantsRemoval = ProcessInfo.processInfo.environment["TRY_REMOVAL"] != nil
let copies = NSRunningApplication.runningApplications(withBundleIdentifier: "io.github.mukula1221.DeskNotifier")
guard let running = copies.first(where: { ($0.executableURL?.path.contains("/DeskNotifier-remove-") ?? false) == wantsRemoval }) else {
    print("沒有在執行")
    exit(mode == "windows" ? 0 : 1)
}

let windows = openWindows(AXUIElementCreateApplication(running.processIdentifier))
if mode == "windows" {
    for window in windows { print(read(window).name) }
    exit(0)
}

guard let front = windows.first else { stop("沒有打開的視窗") }
switch (mode, arguments.count) {
case ("close", 1):
    var button: CFTypeRef?
    guard AXUIElementCopyAttributeValue(front, kAXCloseButtonAttribute as CFString, &button) == .success else { stop("視窗沒有關閉的按鈕") }
    print(press(button as! AXUIElement, "關閉"))
case ("dump", 1):
    for window in windows { list(window, "") }
case ("press", 2), ("press-last", 2):
    let found = windows.lazy.map { buttons($0, called: arguments[1], firstOnly: mode == "press") }.first { !$0.isEmpty }
    guard let button = found?.last else { stop("畫面上沒有「\(arguments[1])」") }
    print(press(button, arguments[1]))
default:
    stop("看不懂：\(arguments.joined(separator: " "))")
}
