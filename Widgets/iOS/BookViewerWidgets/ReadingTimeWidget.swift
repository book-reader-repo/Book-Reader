import SwiftUI
import WidgetKit

struct ReadingTimeEntry: TimelineEntry {
    let date: Date
    let state: BookWidgetState
    let diagnostic: String?
}

struct ReadingTimeProvider: TimelineProvider {
    func placeholder(in context: Context) -> ReadingTimeEntry {
        ReadingTimeEntry(date: Date(), state: .previewSample, diagnostic: nil)
    }

    func getSnapshot(in context: Context, completion: @escaping (ReadingTimeEntry) -> Void) {
        let result: (state: BookWidgetState, diagnostic: String?) = context.isPreview
            ? (BookWidgetState.previewSample, nil)
            : BookWidgetState.loadWithStatus()
        completion(ReadingTimeEntry(date: Date(), state: result.state, diagnostic: result.diagnostic))
    }

    func getTimeline(in context: Context, completion: @escaping (Timeline<ReadingTimeEntry>) -> Void) {
        let result = BookWidgetState.loadWithStatus()
        let entry = ReadingTimeEntry(date: Date(), state: result.state, diagnostic: result.diagnostic)
        completion(Timeline(entries: [entry], policy: .after(WidgetConfig.nextRefreshDate(minutes: 15))))
    }
}

struct ReadingTimeWidgetView: View {
    @Environment(\.widgetFamily) private var family
    let entry: ReadingTimeEntry

    private var topFour: [BookTimeEntry] { entry.state.topFourBooks }
    private var maxSeconds: Int64 { topFour.first?.totalSeconds ?? 1 }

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
    }

    private var smallView: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .firstTextBaseline) {
                Image(systemName: "clock.fill")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(WidgetConfig.accentColor)
                    .widgetAccentableIfAvailable()
                Spacer()
                Text(WidgetConfig.formatDuration(entry.state.grandTotalSeconds))
                    .font(.system(size: 20, weight: .bold, design: .rounded))
                    .monospacedDigitIfAvailable()
                    .foregroundColor(.primary)
                    .minimumScaleFactor(0.75)
                    .lineLimit(1)
            }

            Divider()

            if topFour.isEmpty {
                Spacer(minLength: 0)
                Text(entry.diagnostic ?? "Start reading to track your top books.")
                    .font(.system(size: 11))
                    .foregroundColor(.secondary)
                    .lineLimit(4)
                Spacer(minLength: 0)
            } else {
                VStack(alignment: .leading, spacing: 5) {
                    ForEach(Array(topFour.enumerated()), id: \.element.id) { index, book in
                        HStack(spacing: 4) {
                            Text("\(index + 1)")
                                .font(.system(size: 10, weight: .bold, design: .rounded))
                                .foregroundColor(WidgetConfig.accentColor)
                                .widgetAccentableIfAvailable()
                                .frame(width: 10, alignment: .leading)

                            Text(book.title)
                                .font(.system(size: 11, weight: .medium))
                                .lineLimit(1)
                                .foregroundColor(.primary)

                            Spacer(minLength: 2)

                            Text(WidgetConfig.formatDuration(book.totalSeconds))
                                .font(.system(size: 10, weight: .regular))
                                .monospacedDigitIfAvailable()
                                .foregroundColor(.secondary)
                        }
                    }
                }
                Spacer(minLength: 0)
            }
        }
    }

    private var mediumView: some View {
        HStack(spacing: 14) {
            // Left summary column
            VStack(alignment: .leading, spacing: 4) {
                Image(systemName: "clock.fill")
                    .font(.system(size: 16, weight: .semibold))
                    .foregroundColor(WidgetConfig.accentColor)
                    .widgetAccentableIfAvailable()

                Spacer(minLength: 0)

                Text("TOTAL READ")
                    .font(.system(size: 9, weight: .bold))
                    .trackingIfAvailable(0.6)
                    .foregroundColor(.secondary)

                Text(WidgetConfig.formatDuration(entry.state.grandTotalSeconds))
                    .font(.system(size: 26, weight: .bold, design: .rounded))
                    .monospacedDigitIfAvailable()
                    .foregroundColor(.primary)
                    .minimumScaleFactor(0.7)
                    .lineLimit(1)

                Text(topFour.isEmpty ? "No sessions yet" : "Top \(topFour.count) books")
                    .font(.system(size: 11))
                    .foregroundColor(.secondary)
            }
            .frame(width: 96, alignment: .leading)

            Divider()

            // Right top-4 leaderboard column
            if topFour.isEmpty {
                VStack(alignment: .leading, spacing: 4) {
                    Text(entry.diagnostic != nil ? "Widget read issue" : "No reading time yet")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(.primary)
                    Text(entry.diagnostic ?? "Open a book to start building your reading summary.")
                        .font(.system(size: 11))
                        .foregroundColor(.secondary)
                        .lineLimit(4)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            } else {
                VStack(alignment: .leading, spacing: 7) {
                    ForEach(Array(topFour.enumerated()), id: \.element.id) { index, book in
                        VStack(alignment: .leading, spacing: 2.5) {
                            HStack(spacing: 5) {
                                Text("\(index + 1).")
                                    .font(.system(size: 11, weight: .bold, design: .rounded))
                                    .foregroundColor(WidgetConfig.accentColor)
                                    .widgetAccentableIfAvailable()

                                Text(book.title)
                                    .font(.system(size: 12, weight: .medium))
                                    .lineLimit(1)
                                    .foregroundColor(.primary)

                                Spacer(minLength: 4)

                                Text(WidgetConfig.formatDuration(book.totalSeconds))
                                    .font(.system(size: 11, weight: .medium))
                                    .monospacedDigitIfAvailable()
                                    .foregroundColor(.secondary)
                            }

                            GeometryReader { geo in
                                ZStack(alignment: .leading) {
                                    Capsule()
                                        .fill(Color.primary.opacity(0.08))
                                    Capsule()
                                        .fill(WidgetConfig.accentColor)
                                        .frame(width: max(6, geo.size.width * CGFloat(book.totalSeconds) / CGFloat(max(maxSeconds, 1))))
                                        .widgetAccentableIfAvailable()
                                }
                            }
                            .frame(height: 3)
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
    }
}

struct ReadingTimeWidget: Widget {
    let kind: String = "ReadingTimeWidget"

    var body: some WidgetConfiguration {
        StaticConfiguration(kind: kind, provider: ReadingTimeProvider()) { entry in
            ReadingTimeWidgetView(entry: entry)
        }
        .configurationDisplayName("Reading Time")
        .description("Total time read with your top four books.")
        .supportedFamilies([.systemSmall, .systemMedium])
    }
}
