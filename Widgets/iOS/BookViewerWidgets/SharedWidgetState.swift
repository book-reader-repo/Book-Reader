import SwiftUI
import UIKit
import WidgetKit

enum WidgetConfig {
    static let defaultAppGroupId = "group.com.bookviewer.ios"
    static let appGroupId: String = resolveAppGroupId()
    static let stateFileName = "widget_state.json"

    private static func readGroupsFromProvisioningProfile() -> [String] {
        guard let url = Bundle.main.url(forResource: "embedded", withExtension: "mobileprovision"),
              let data = try? Data(contentsOf: url),
              let startRange = data.range(of: Data("<?xml".utf8)),
              let endRange = data.range(of: Data("</plist>".utf8), in: startRange.lowerBound..<data.endIndex) else {
            return []
        }

        let plistData = data.subdata(in: startRange.lowerBound..<endRange.upperBound)
        guard let plist = try? PropertyListSerialization.propertyList(from: plistData, options: [], format: nil) as? [String: Any],
              let entitlements = plist["Entitlements"] as? [String: Any],
              let groups = entitlements["com.apple.security.application-groups"] as? [String] else {
            return []
        }

        return groups
    }

    private static func resolveAppGroupId() -> String {
        var candidates = readGroupsFromProvisioningProfile()
        if let altGroups = Bundle.main.object(forInfoDictionaryKey: "ALTAppGroups") as? [String] {
            for group in altGroups where !candidates.contains(group) {
                candidates.append(group)
            }
        }

        // 1. Exact default match
        if FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: defaultAppGroupId) != nil {
            return defaultAppGroupId
        }

        // 2. Team-suffixed default prefix (e.g., group.com.bookviewer.ios.TEAMID)
        let prefix = defaultAppGroupId + "."
        for group in candidates where group.hasPrefix(prefix) {
            if FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: group) != nil {
                return group
            }
        }

        // 3. Any remaining granted App Group returned by the provisioning profile or ALTAppGroups
        for group in candidates where !group.isEmpty {
            if FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: group) != nil {
                return group
            }
        }

        return defaultAppGroupId
    }

    static func nextRefreshDate(minutes: Int = 15) -> Date {
        Calendar.current.date(byAdding: .minute, value: minutes, to: Date())
            ?? Date().addingTimeInterval(TimeInterval(minutes * 60))
    }

    static func adaptiveColor(_ uiColor: UIColor) -> Color {
        if #available(iOSApplicationExtension 15.0, iOS 15.0, *) {
            return Color(uiColor: uiColor)
        }
        return Color(uiColor)
    }

    static var accentColor: Color {
        adaptiveColor(UIColor { traits in
            traits.userInterfaceStyle == .dark
                ? UIColor(red: 232/255, green: 122/255, blue: 84/255, alpha: 1) // #E87A54
                : UIColor(red: 200/255, green: 90/255, blue: 50/255, alpha: 1)  // #C85A32
        })
    }

    static var surfaceBackground: Color {
        adaptiveColor(.systemBackground)
    }

    static var coverPlaceholderFill: Color {
        adaptiveColor(.secondarySystemFill)
    }

    static func formatDuration(_ totalSeconds: Int64) -> String {
        if totalSeconds < 60 { return "\(totalSeconds)s" }
        let hours = totalSeconds / 3600
        let minutes = (totalSeconds % 3600) / 60
        return hours >= 1 ? "\(hours)h \(minutes)m" : "\(minutes)m"
    }

    static func resumeURL(for folder: String) -> URL? {
        var components = URLComponents()
        components.scheme = "bookviewer"
        components.host = "resume"
        components.queryItems = [URLQueryItem(name: "folder", value: folder)]
        return components.url
    }
}

extension View {
    @ViewBuilder
    func widgetContainerBackground<Background: View>(_ background: Background) -> some View {
        if #available(iOSApplicationExtension 17.0, iOS 17.0, *) {
            self.containerBackground(for: .widget) {
                background
            }
        } else {
            self.padding()
                .background(background)
        }
    }

    @ViewBuilder
    func widgetAccentableIfAvailable() -> some View {
        if #available(iOSApplicationExtension 16.0, iOS 16.0, *) {
            self.widgetAccentable()
        } else {
            self
        }
    }

    @ViewBuilder
    func widgetTintIfAvailable(_ color: Color) -> some View {
        if #available(iOSApplicationExtension 15.0, iOS 15.0, *) {
            self.tint(color)
        } else {
            self.accentColor(color)
        }
    }

    @ViewBuilder
    func monospacedDigitIfAvailable() -> some View {
        if #available(iOSApplicationExtension 15.0, iOS 15.0, *) {
            self.monospacedDigit()
        } else {
            self
        }
    }
}

extension Text {
    func trackingIfAvailable(_ amount: CGFloat) -> Text {
        if #available(iOSApplicationExtension 16.0, iOS 16.0, *) {
            return self.tracking(amount)
        }
        return self
    }
}

struct BookTimeEntry: Codable, Identifiable, Sendable {
    let folderPath: String
    let title: String
    let totalSeconds: Int64

    var id: String { folderPath }

    enum CodingKeys: String, CodingKey {
        case folderPath = "FolderPath"
        case title = "Title"
        case totalSeconds = "TotalSeconds"
    }
}

struct BookWidgetState: Codable, Sendable {
    var lastBookFolder: String = ""
    var lastBookTitle: String = ""
    var lastBookIdLabel: String = ""
    var lastCoverFileName: String = ""
    var lastPageIndex: Int = -1
    var lastTotalPages: Int = 0
    var grandTotalSeconds: Int64 = 0
    var bookTimes: [BookTimeEntry] = []

    enum CodingKeys: String, CodingKey {
        case lastBookFolder = "LastBookFolder"
        case lastBookTitle = "LastBookTitle"
        case lastBookIdLabel = "LastBookIdLabel"
        case lastCoverFileName = "LastCoverFileName"
        case lastPageIndex = "LastPageIndex"
        case lastTotalPages = "LastTotalPages"
        case grandTotalSeconds = "GrandTotalSeconds"
        case bookTimes = "BookTimes"
    }

    var progress: Double {
        guard lastPageIndex >= 0, lastTotalPages > 0 else { return 0 }
        return min(max(Double(lastPageIndex + 1) / Double(lastTotalPages), 0), 1)
    }

    var topFourBooks: [BookTimeEntry] {
        bookTimes
            .filter { $0.totalSeconds > 0 }
            .sorted { $0.totalSeconds > $1.totalSeconds }
            .prefix(4)
            .map { $0 }
    }

    static func loadWithStatus() -> (state: BookWidgetState, diagnostic: String?) {
        guard let container = FileManager.default.containerURL(
            forSecurityApplicationGroupIdentifier: WidgetConfig.appGroupId
        ) else {
            return (BookWidgetState(), "No group: \(WidgetConfig.appGroupId)")
        }

        let fileURL = container.appendingPathComponent(WidgetConfig.stateFileName)
        guard FileManager.default.fileExists(atPath: fileURL.path) else {
            return (BookWidgetState(), "No file in \(WidgetConfig.appGroupId)")
        }

        let data: Data
        do {
            data = try Data(contentsOf: fileURL)
        } catch {
            return (BookWidgetState(), "Read err: \(error.localizedDescription)")
        }

        do {
            let state = try JSONDecoder().decode(BookWidgetState.self, from: data)
            return (state, nil)
        } catch {
            return (BookWidgetState(), "Decode err")
        }
    }

    static func load() -> BookWidgetState {
        loadWithStatus().state
    }

    static func loadCoverImage(fileName: String) -> UIImage? {
        guard !fileName.isEmpty,
              let container = FileManager.default.containerURL(
                  forSecurityApplicationGroupIdentifier: WidgetConfig.appGroupId
              ) else {
            return nil
        }
        let coverURL = container.appendingPathComponent(fileName)
        return UIImage(contentsOfFile: coverURL.path)
    }

    static var previewSample: BookWidgetState {
        BookWidgetState(
            lastBookFolder: "/Books/book_101",
            lastBookTitle: "Modern Design Systems",
            lastBookIdLabel: "#101",
            lastCoverFileName: "",
            lastPageIndex: 41,
            lastTotalPages: 120,
            grandTotalSeconds: 18540,
            bookTimes: [
                BookTimeEntry(folderPath: "1", title: "Modern Design Systems", totalSeconds: 7800),
                BookTimeEntry(folderPath: "2", title: "Typography Essentials", totalSeconds: 5100),
                BookTimeEntry(folderPath: "3", title: "Editorial Grids", totalSeconds: 3420),
                BookTimeEntry(folderPath: "4", title: "Color & Contrast", totalSeconds: 2220)
            ]
        )
    }
}

struct BookCoverThumbnail: View {
    let image: UIImage?
    let width: CGFloat
    let height: CGFloat

    @ViewBuilder
    private var coverContent: some View {
        if let image {
            if #available(iOSApplicationExtension 18.0, iOS 18.0, *) {
                Image(uiImage: image)
                    .resizable()
                    .widgetAccentedRenderingMode(.fullColor)
                    .scaledToFill()
            } else {
                Image(uiImage: image)
                    .resizable()
                    .scaledToFill()
            }
        } else {
            ZStack {
                WidgetConfig.coverPlaceholderFill
                Image(systemName: "book.closed.fill")
                    .font(.system(size: width * 0.34, weight: .semibold))
                    .foregroundColor(.secondary)
            }
        }
    }

    var body: some View {
        coverContent
            .frame(width: width, height: height)
            .overlay(
                HStack(spacing: 0) {
                    Rectangle()
                        .fill(Color.black.opacity(0.22))
                        .frame(width: 3.5)
                    Rectangle()
                        .fill(Color.white.opacity(0.28))
                        .frame(width: 1)
                },
                alignment: .leading
            )
            .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
            .overlay(
                RoundedRectangle(cornerRadius: 8, style: .continuous)
                    .strokeBorder(Color.primary.opacity(0.10), lineWidth: 0.5)
            )
            .shadow(color: Color.black.opacity(0.12), radius: 4, x: 0, y: 2)
    }
}
