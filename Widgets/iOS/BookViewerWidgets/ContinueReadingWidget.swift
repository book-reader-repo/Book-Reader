import SwiftUI
import UIKit
import WidgetKit

struct ContinueReadingEntry: TimelineEntry {
    let date: Date
    let state: BookWidgetState
    let coverImage: UIImage?
    let diagnostic: String?
}

struct ContinueReadingProvider: TimelineProvider {
    func placeholder(in context: Context) -> ContinueReadingEntry {
        ContinueReadingEntry(
            date: Date(),
            state: .previewSample,
            coverImage: nil,
            diagnostic: nil
        )
    }

    func getSnapshot(in context: Context, completion: @escaping (ContinueReadingEntry) -> Void) {
        if context.isPreview {
            completion(placeholder(in: context))
            return
        }
        let result = BookWidgetState.loadWithStatus()
        let cover = BookWidgetState.loadCoverImage(fileName: result.state.lastCoverFileName)
        completion(ContinueReadingEntry(
            date: Date(),
            state: result.state,
            coverImage: cover,
            diagnostic: result.diagnostic
        ))
    }

    func getTimeline(in context: Context, completion: @escaping (Timeline<ContinueReadingEntry>) -> Void) {
        let result = BookWidgetState.loadWithStatus()
        let cover = BookWidgetState.loadCoverImage(fileName: result.state.lastCoverFileName)
        let entry = ContinueReadingEntry(
            date: Date(),
            state: result.state,
            coverImage: cover,
            diagnostic: result.diagnostic
        )
        completion(Timeline(
            entries: [entry],
            policy: .after(WidgetConfig.nextRefreshDate(minutes: 15))
        ))
    }
}

struct ContinueReadingWidgetView: View {
    @Environment(\.widgetFamily) private var family
    let entry: ContinueReadingEntry

    private var hasBook: Bool {
        !entry.state.lastBookFolder.isEmpty
    }

    private var subtitleText: String {
        if hasBook {
            if entry.state.lastPageIndex >= 0 && entry.state.lastTotalPages > 0 {
                return "Page \(entry.state.lastPageIndex + 1) of \(entry.state.lastTotalPages)"
            }
            return entry.state.lastBookIdLabel
        }
        return entry.diagnostic ?? "Open your bookshelf"
    }

    var body: some View {
        Group {
            switch family {
            case .systemSmall:
                smallView
            default:
                mediumView
            }
        }
        .widgetContainerBackground(WidgetConfig.surfaceBackground)
        .widgetURL(hasBook ? WidgetConfig.resumeURL(for: entry.state.lastBookFolder) : nil)
    }

    private var smallView: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .top) {
                BookCoverThumbnail(image: entry.coverImage, width: 42, height: 58)
                Spacer()
                WidgetRefreshButton()
            }

            Spacer(minLength: 2)

            Text(hasBook ? (entry.state.lastBookTitle.isEmpty ? "Untitled" : entry.state.lastBookTitle) : "No Book Yet")
                .font(.system(size: 13, weight: .semibold))
                .foregroundColor(.primary)
                .lineLimit(2)

            Text(subtitleText)
                .font(.system(size: 11))
                .foregroundColor(.secondary)
                .lineLimit(hasBook ? 1 : 3)

            if hasBook && entry.state.lastTotalPages > 0 {
                ProgressView(value: entry.state.progress)
                    .widgetTintIfAvailable(WidgetConfig.accentColor)
            }
        }
    }

    private var mediumView: some View {
        HStack(alignment: .center, spacing: 14) {
            BookCoverThumbnail(image: entry.coverImage, width: 70, height: 98)

            VStack(alignment: .leading, spacing: 4) {
                HStack(alignment: .center, spacing: 6) {
                    HStack(spacing: 4) {
                        Image(systemName: "book.fill")
                            .font(.system(size: 10, weight: .semibold))
                        Text("CONTINUE READING")
                            .font(.system(size: 10, weight: .bold))
                            .trackingIfAvailable(0.6)
                    }
                    .foregroundColor(WidgetConfig.accentColor)
                    .widgetAccentableIfAvailable()

                    Spacer(minLength: 4)

                    WidgetRefreshButton()
                }

                Text(hasBook ? (entry.state.lastBookTitle.isEmpty ? "Untitled" : entry.state.lastBookTitle) : "Your Bookshelf is Ready")
                    .font(.system(size: 16, weight: .semibold))
                    .foregroundColor(.primary)
                    .lineLimit(2)

                Text(subtitleText)
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.secondary)
                    .lineLimit(hasBook ? 1 : 3)

                Spacer(minLength: 4)

                HStack(alignment: .center, spacing: 10) {
                    if hasBook && entry.state.lastTotalPages > 0 {
                        ProgressView(value: entry.state.progress)
                            .widgetTintIfAvailable(WidgetConfig.accentColor)
                    } else {
                        Spacer()
                    }

                    Text("Resume")
                        .font(.system(size: 11, weight: .semibold))
                        .foregroundColor(.white)
                        .lineLimit(1)
                        .padding(.horizontal, 11)
                        .padding(.vertical, 5)
                        .background(WidgetConfig.accentColor)
                        .clipShape(Capsule())
                }
            }
        }
    }
}

struct ContinueReadingWidget: Widget {
    let kind: String = "ContinueReadingWidget"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: kind, provider: ContinueReadingProvider()) { entry in
            ContinueReadingWidgetView(entry: entry)
        }
        .configurationDisplayName("Continue Reading")
        .description("Pick up right where you left off.")
        .supportedFamilies([.systemSmall, .systemMedium])
    }
}
