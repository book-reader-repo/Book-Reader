import SwiftUI
import WidgetKit

struct ContinueReadingEntry: TimelineEntry {
    let date: Date
    let state: BookWidgetState
    let coverImage: UIImage?
    let diagnostic: String?
}

struct ContinueReadingProvider: TimelineProvider {
    func placeholder(in context: Context) -> ContinueReadingEntry {
        ContinueReadingEntry(date: Date(), state: .previewSample, coverImage: nil, diagnostic: nil)
    }

    func getSnapshot(in context: Context, completion: @escaping (ContinueReadingEntry) -> Void) {
        let result: (state: BookWidgetState, diagnostic: String?) = context.isPreview
            ? (BookWidgetState.previewSample, nil)
            : BookWidgetState.loadWithStatus()
        let cover = context.isPreview ? nil : BookWidgetState.loadCoverImage(fileName: result.state.lastCoverFileName)
        completion(ContinueReadingEntry(date: Date(), state: result.state, coverImage: cover, diagnostic: result.diagnostic))
    }

    func getTimeline(in context: Context, completion: @escaping (Timeline<ContinueReadingEntry>) -> Void) {
        let result = BookWidgetState.loadWithStatus()
        let cover = BookWidgetState.loadCoverImage(fileName: result.state.lastCoverFileName)
        let entry = ContinueReadingEntry(date: Date(), state: result.state, coverImage: cover, diagnostic: result.diagnostic)
        completion(Timeline(entries: [entry], policy: .after(WidgetConfig.nextRefreshDate(minutes: 15))))
    }
}

@available(iOSApplicationExtension 16.0, iOS 16.0, *)
private struct AdaptiveResumePill: View {
    @Environment(\.widgetRenderingMode) private var renderingMode

    var body: some View {
        Text("Resume")
            .font(.system(size: 12, weight: .semibold))
            .padding(.horizontal, 12)
            .padding(.vertical, 5)
            .foregroundColor(renderingMode == .fullColor ? Color.white : Color.primary)
            .background(
                Capsule()
                    .fill(renderingMode == .fullColor ? WidgetConfig.accentColor : Color.primary.opacity(0.18))
            )
            .widgetAccentable()
    }
}

private struct ResumePill: View {
    var body: some View {
        if #available(iOSApplicationExtension 16.0, iOS 16.0, *) {
            AdaptiveResumePill()
        } else {
            Text("Resume")
                .font(.system(size: 12, weight: .semibold))
                .padding(.horizontal, 12)
                .padding(.vertical, 5)
                .foregroundColor(Color.white)
                .background(Capsule().fill(WidgetConfig.accentColor))
        }
    }
}

struct ContinueReadingWidgetView: View {
    @Environment(\.widgetFamily) private var family
    let entry: ContinueReadingEntry

    private var hasBook: Bool { !entry.state.lastBookFolder.isEmpty }

    private var subtitleText: String {
        guard hasBook else { return entry.diagnostic ?? "Open your bookshelf" }
        if entry.state.lastPageIndex >= 0 && entry.state.lastTotalPages > 0 {
            return "Page \(entry.state.lastPageIndex + 1) of \(entry.state.lastTotalPages)"
        }
        return entry.state.lastBookIdLabel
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
        .widgetURL(hasBook ? WidgetConfig.resumeURL(for: entry.state.lastBookFolder) : nil)
        .widgetContainerBackground(WidgetConfig.surfaceBackground)
    }

    private var smallView: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(alignment: .top) {
                BookCoverThumbnail(image: entry.coverImage, width: 42, height: 58)
                Spacer()
                Image(systemName: "play.circle.fill")
                    .font(.system(size: 20, weight: .medium))
                    .foregroundColor(WidgetConfig.accentColor)
                    .widgetAccentableIfAvailable()
            }

            Spacer(minLength: 0)

            VStack(alignment: .leading, spacing: 2) {
                Text(hasBook ? entry.state.lastBookTitle : "No Book Yet")
                    .font(.system(size: 13, weight: .semibold))
                    .lineLimit(2)
                    .foregroundColor(.primary)

                Text(subtitleText)
                    .font(.system(size: 11, weight: .regular))
                    .foregroundColor(.secondary)
                    .lineLimit(hasBook ? 1 : 3)
            }

            if hasBook && entry.state.lastTotalPages > 0 {
                ProgressView(value: entry.state.progress)
                    .widgetTintIfAvailable(WidgetConfig.accentColor)
                    .widgetAccentableIfAvailable()
            }
        }
    }

    private var mediumView: some View {
        HStack(spacing: 14) {
            BookCoverThumbnail(image: entry.coverImage, width: 70, height: 98)

            VStack(alignment: .leading, spacing: 6) {
                HStack(spacing: 4) {
                    Image(systemName: "book.fill")
                        .font(.system(size: 10, weight: .semibold))
                    Text("CONTINUE READING")
                        .font(.system(size: 10, weight: .bold))
                        .trackingIfAvailable(0.6)
                }
                .foregroundColor(WidgetConfig.accentColor)
                .widgetAccentableIfAvailable()

                Text(hasBook ? entry.state.lastBookTitle : "Your Bookshelf is Ready")
                    .font(.system(size: 16, weight: .semibold))
                    .lineLimit(2)
                    .foregroundColor(.primary)

                Text(subtitleText)
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.secondary)
                    .lineLimit(hasBook ? 1 : 3)

                Spacer(minLength: 0)

                HStack(spacing: 10) {
                    if hasBook && entry.state.lastTotalPages > 0 {
                        ProgressView(value: entry.state.progress)
                            .widgetTintIfAvailable(WidgetConfig.accentColor)
                            .widgetAccentableIfAvailable()
                    } else {
                        Spacer()
                    }

                    ResumePill()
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
        .description("Pick up right where you left off in your current book.")
        .supportedFamilies([.systemSmall, .systemMedium])
    }
}
