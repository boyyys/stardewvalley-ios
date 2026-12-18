import SwiftUI
import UIKit

/// Original grey pixel-art controls for mobile style, drawn one square at a time so they stay sharp.
/// Each art pixel is 3 points wide. Main thread only.
enum SVPixelArt {
    static let cell: CGFloat = 3
    private static var cache: [String: UIImage] = [:]

    private typealias RGBA = (r: UInt8, g: UInt8, b: UInt8, a: UInt8)
    private static let outline: RGBA = (38, 38, 44, 255)
    private static let highlight: RGBA = (214, 214, 220, 255)
    private static let light: RGBA = (176, 176, 184, 255)
    private static let mid: RGBA = (146, 146, 155, 255)
    private static let dark: RGBA = (108, 108, 118, 255)
    private static let ink: RGBA = (250, 248, 240, 255)
    private static let inkShadow: RGBA = (70, 70, 80, 255)

    enum Icon: String {
        case hammer, hand, menu

        init?(symbolName: String?) {
            switch symbolName {
            case "hammer.fill": self = .hammer
            case "hand.tap.fill": self = .hand
            case "line.3.horizontal": self = .menu
            default: return nil
            }
        }

        var rows: [String] {
            switch self {
            case .hammer:
                return [
                    "..######...",
                    ".########..",
                    ".#########.",
                    ".########..",
                    "....##.....",
                    "....##.....",
                    "....##.....",
                    "....##.....",
                    "....##.....",
                    "....##.....",
                    "....##.....",
                ]
            case .hand:
                return [
                    "...##.....",
                    "...##.....",
                    "...##.....",
                    "...##.....",
                    "...####...",
                    "...######.",
                    "##.#######",
                    "##########",
                    ".#########",
                    "..########",
                    "..#######.",
                    "...#####..",
                ]
            case .menu:
                return [
                    "#######",
                    ".......",
                    "#######",
                    ".......",
                    "#######",
                ]
            }
        }
    }

    // ---- Sprites -----------------------------------------------------------

    /// Round button or joystick knob.
    static func disc(cells n: Int, pressed: Bool = false, icon: Icon? = nil) -> UIImage {
        cached("disc-\(n)-\(pressed)-\(icon?.rawValue ?? "")") {
            var grid = Grid(width: n, height: n)
            let center = Double(n - 1) / 2
            let radius = Double(n) / 2
            for y in 0..<n {
                for x in 0..<n {
                    let dx = Double(x) - center
                    let dy = Double(y) - center
                    let distance = (dx * dx + dy * dy).squareRoot()
                    if distance > radius - 0.15 { continue }
                    // -1 at the top left (lit) to 1 at the bottom right (shaded); flipped while pressed.
                    let slope = (dx + dy) / (radius * 1.414) * (pressed ? -1 : 1)
                    let color: RGBA
                    if distance > radius - 1.2 {
                        color = outline
                    } else if distance > radius - 2.6 {
                        color = slope < -0.25 ? highlight : (slope > 0.25 ? dark : light)
                    } else if pressed {
                        color = dark
                    } else {
                        let checker = (x + y) % 2 == 0
                        if slope < -0.42 {
                            color = light
                        } else if slope < -0.16 {
                            color = checker ? light : mid
                        } else if slope < 0.30 {
                            color = mid
                        } else {
                            color = checker ? dark : mid
                        }
                    }
                    grid.set(x, y, color)
                }
            }
            if let icon {
                grid.stamp(icon.rows, color: ink, shadow: inkShadow, yOffset: pressed ? 1 : 0)
            }
            return grid
        }
    }

    /// See-through joystick base with a ring and four arrows. `cells` should be even.
    static func joystickBase(cells n: Int) -> UIImage {
        cached("base-\(n)") {
            var grid = Grid(width: n, height: n)
            let center = Double(n - 1) / 2
            let radius = Double(n) / 2
            for y in 0..<n {
                for x in 0..<n {
                    let dx = Double(x) - center
                    let dy = Double(y) - center
                    let distance = (dx * dx + dy * dy).squareRoot()
                    if distance > radius - 0.15 { continue }
                    let color: RGBA
                    if distance > radius - 1.2 {
                        color = (38, 38, 44, 200)
                    } else if distance > radius - 3.2 {
                        color = (176, 176, 184, 200)
                    } else if distance > radius - 4.2 {
                        color = (38, 38, 44, 170)
                    } else {
                        color = (30, 30, 36, 80)
                    }
                    grid.set(x, y, color)
                }
            }
            let middle = n / 2
            let arrow: RGBA = (214, 214, 220, 190)
            for row in 0..<3 {
                for k in -(row + 1)..<(row + 1) {
                    grid.set(middle + k, 6 + row, arrow)
                    grid.set(middle + k, n - 7 - row, arrow)
                    grid.set(6 + row, middle + k, arrow)
                    grid.set(n - 7 - row, middle + k, arrow)
                }
            }
            return grid
        }
    }

    /// Small panel with stepped corners that stretches to any size (4 fixed cells on each side).
    static func panel(pressed: Bool = false, highlighted: Bool = false) -> UIImage {
        cached("panel-\(pressed)-\(highlighted)") {
            let n = 11
            let fill: RGBA = highlighted ? (62, 132, 72, 255) : (pressed ? dark : mid)
            let lit: RGBA = highlighted ? (122, 196, 124, 255) : highlight
            let shade: RGBA = highlighted ? (38, 88, 48, 255) : dark
            var grid = Grid(width: n, height: n)
            for y in 0..<n {
                for x in 0..<n {
                    let fromSide = min(x, n - 1 - x)
                    let fromTop = min(y, n - 1 - y)
                    if fromSide + fromTop < 2 { continue }
                    let color: RGBA
                    if fromSide == 0 || fromTop == 0 || fromSide + fromTop == 2 {
                        color = outline
                    } else if y == 1 || x == 1 {
                        color = pressed ? shade : lit
                    } else if y == n - 2 || x == n - 2 {
                        color = pressed ? lit : shade
                    } else {
                        color = fill
                    }
                    grid.set(x, y, color)
                }
            }
            return grid
        }
    }

    // ---- Drawing -----------------------------------------------------------

    private struct Grid {
        let width: Int
        let height: Int
        private var bytes: [UInt8]

        init(width: Int, height: Int) {
            self.width = width
            self.height = height
            bytes = [UInt8](repeating: 0, count: width * height * 4)
        }

        private func isInside(_ x: Int, _ y: Int) -> Bool {
            x >= 0 && y >= 0 && x < width && y < height
        }

        mutating func set(_ x: Int, _ y: Int, _ c: RGBA) {
            guard isInside(x, y) else { return }
            let i = (y * width + x) * 4
            let alpha = Int(c.a) // colors are stored premultiplied
            bytes[i] = UInt8(Int(c.r) * alpha / 255)
            bytes[i + 1] = UInt8(Int(c.g) * alpha / 255)
            bytes[i + 2] = UInt8(Int(c.b) * alpha / 255)
            bytes[i + 3] = c.a
        }

        /// Draws an icon in the middle with a one-cell shadow, staying inside the button.
        mutating func stamp(_ rows: [String], color: RGBA, shadow: RGBA, yOffset: Int) {
            let iconWidth = rows.first?.count ?? 0
            let left = Int((Double(width - iconWidth) / 2).rounded(.down))
            let top = Int((Double(height - rows.count) / 2).rounded(.down)) + yOffset
            for (shift, paint) in [(1, shadow), (0, color)] {
                for (rowIndex, row) in rows.enumerated() {
                    for (columnIndex, character) in row.enumerated() where character == "#" {
                        let x = left + columnIndex + shift
                        let y = top + rowIndex + shift
                        if isInside(x, y) && bytes[(y * width + x) * 4 + 3] != 0 {
                            set(x, y, paint)
                        }
                    }
                }
            }
        }

        func makeImage() -> UIImage {
            guard let provider = CGDataProvider(data: Data(bytes) as CFData),
                  let image = CGImage(
                    width: width, height: height,
                    bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: width * 4,
                    space: CGColorSpaceCreateDeviceRGB(),
                    bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.premultipliedLast.rawValue),
                    provider: provider, decode: nil, shouldInterpolate: false, intent: .defaultIntent
                  )
            else { return UIImage() }
            // This scale makes one art pixel exactly `cell` points wide.
            return UIImage(cgImage: image, scale: 1 / SVPixelArt.cell, orientation: .up)
        }
    }

    private static func cached(_ key: String, _ make: () -> Grid) -> UIImage {
        if let image = cache[key] { return image }
        let image = make().makeImage()
        cache[key] = image
        return image
    }
}

struct SVPixelImage: View {
    let image: UIImage

    var body: some View {
        Image(uiImage: image)
            .interpolation(.none)
            .resizable()
            .frame(width: image.size.width, height: image.size.height)
    }
}

struct SVPixelPanel: View {
    var pressed: Bool = false
    var highlighted: Bool = false

    var body: some View {
        let inset = SVPixelArt.cell * 4
        Image(uiImage: SVPixelArt.panel(pressed: pressed, highlighted: highlighted))
            .interpolation(.none)
            .resizable(capInsets: EdgeInsets(top: inset, leading: inset, bottom: inset, trailing: inset), resizingMode: .stretch)
    }
}

struct SVPixelFaceButton: View {
    let item: SVVirtualControlItem
    let diameter: CGFloat
    let isPressed: Bool

    var body: some View {
        let icon = SVPixelArt.Icon(symbolName: item.symbolName)
        ZStack {
            SVPixelImage(image: SVPixelArt.disc(
                cells: max(13, Int((diameter / SVPixelArt.cell).rounded())),
                pressed: isPressed,
                icon: icon
            ))
            if icon == nil {
                SVPixelLabel(item: item, size: max(12, diameter * 0.30))
                    .offset(y: isPressed ? SVPixelArt.cell : 0)
                    .frame(maxWidth: diameter * 0.8)
            }
        }
        .frame(width: diameter, height: diameter)
        .contentShape(Circle())
    }
}

struct SVPixelBarButton: View {
    let item: SVVirtualControlItem
    let width: CGFloat
    let height: CGFloat
    let isPressed: Bool

    var body: some View {
        SVPixelLabel(item: item, size: max(11, height * 0.38))
            .offset(y: isPressed ? SVPixelArt.cell : 0)
            .padding(.horizontal, 10)
            .frame(minWidth: width, minHeight: max(30, height))
            .background(SVPixelPanel(pressed: isPressed))
            .fixedSize()
            .contentShape(Rectangle())
    }
}

private struct SVPixelLabel: View {
    let item: SVVirtualControlItem
    let size: CGFloat

    var body: some View {
        Group {
            if let symbol = item.symbolName, !symbol.isEmpty {
                Image(systemName: symbol)
            } else {
                Text(item.label)
                    .lineLimit(1)
                    .minimumScaleFactor(0.5)
            }
        }
        .font(.system(size: size, weight: .heavy, design: .monospaced))
        .foregroundColor(Color(red: 0.98, green: 0.97, blue: 0.94))
        .shadow(color: Color(red: 0.27, green: 0.27, blue: 0.31), radius: 0, x: 1.5, y: 1.5)
    }
}
