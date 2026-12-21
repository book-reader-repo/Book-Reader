import SwiftUI
import WidgetKit

struct ReadingTimeEntry: TimelineEntry {
    let date: Date
    let state: BookWidgetState
    let diagnostic: String?
}

struct ReadingTimeProvider: TimelineProvider {
    func placeholder(in context: Context) -> ReadingTimeEntry {
        ReadingTimeEntry(
            date: Date(),
            state: .previewSample,
            diagnostic: nil
        )
    }

    func getSnapshot(in context: Context, completion: @escaping (ReadingTimeEntry) -> Void) {
        if context.isPreview {
            completion(placeholder(in: context))
            return
        }
        let result = BookWidgetState.loadWithStatus()
        completion(ReadingTimeEntry(
            date: Date(),
            state: result.state,
            diagnostic: result.diagnostic
        ))
    }

    func getTimeline(in context: Context, completion: @escaping (Timeline<ReadingTimeEntry>) -> Void) {
        let result = BookWidgetState.loadWithStatus()
        let entry = ReadingTimeEntry(
            date: Date(),
            state: result.state,
            diagnostic: result.diagnostic
        )
        completion(Timeline(
            entries: [entry],
            policy: .after(WidgetConfig.nextRefreshDate(minutes: 15))
        ))
    }
}

struct ReadingTimeWidgetView: View {
    @Environment(\.widgetFamily) private var family
    let entry: ReadingTimeEntry

    private var topFour: [BookTimeEntry] {
        entry.state.topFourBooks
    }

    private var maxSeconds: Double {
        max(Double(topFour.first?.totalSeconds ?? 0), 1.0)
    }

    var body: some View {
        Group {
            switch family {
            case .systemSmall:
                smallView
                    .widgetURL(topFour.first.flatMap { WidgetConfig.resumeURL(for: $0.folderPath) })
            default:
                mediumView
            }
        }
        .widgetContainerBackground(WidgetConfig.surfaceBackground)
    }

    private var smallView: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(alignment: .center, spacing: 4) {
                Image(systemName: "clock.fill")
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundColor(WidgetConfig.accentColor)
                    .widgetAccentableIfAvailable()
                Text(WidgetConfig.formatDuration(entry.state.grandTotalSeconds))
                    .font(.system(size: 17, weight: .bold, design: .rounded))
                    .monospacedDigitIfAvailable()
                    .foregroundColor(.primary)
                    .minimumScaleFactor(0.7)
                    .lineLimit(1)
                Spacer(minLength: 2)
                WidgetRefreshButton()
            }

            Divider()

            if topFour.isEmpty {
                Spacer(minLength: 2)
                Text(entry.diagnostic ?? "Start reading to track your top books.")
                    .font(.system(size: 11))
                    .foregroundColor(.secondary)
                    .lineLimit(4)
                Spacer(minLength: 2)
            } else {
                VStack(alignment: .leading, spacing: 4) {
                    ForEach(Array(topFour.enumerated()), id: \.offset) { index, book in
                        HStack(alignment: .center, spacing: 4) {
                            Text("\(index + 1)")
                                .font(.system(size: 10, weight: .bold))
                                .foregroundColor(WidgetConfig.accentColor)
                                .widgetAccentableIfAvailable()
                            Text(book.title.isEmpty ? "Untitled" : book.title)
                                .font(.system(size: 11, weight: .medium))
                                .foregroundColor(.primary)
                                .lineLimit(1)
                            Spacer(minLength: 2)
                            Text(WidgetConfig.formatDuration(book.totalSeconds))
                                .font(.system(size: 10))
                                .monospacedDigitIfAvailable()
                                .foregroundColor(.secondary)
                                .lineLimit(1)
                        }
                    }
                }
                Spacer(minLength: 0)
            }
        }
    }

    private var mediumView: some View {
        HStack(alignment: .center, spacing: 12) {
            VStack(alignment: .leading, spacing: 2) {
                HStack(alignment: .center) {
                    Image(systemName: "clock.fill")
                        .font(.system(size: 16, weight: .semibold))
                        .foregroundColor(WidgetConfig.accentColor)
                        .widgetAccentableIfAvailable()
                    Spacer()
                    WidgetRefreshButton()
                }

                Spacer(minLength: 4)

                Text("TOTAL READ")
                    .font(.system(size: 9, weight: .bold))
                    .trackingIfAvailable(0.5)
                    .foregroundColor(.secondary)

                Text(WidgetConfig.formatDuration(entry.state.grandTotalSeconds))
                    .font(.system(size: 24, weight: .bold, design: .rounded))
                    .monospacedDigitIfAvailable()
                    .foregroundColor(.primary)
                    .minimumScaleFactor(0.7)
                    .lineLimit(1)

                Text(topFour.isEmpty ? "No sessions yet" : "Top \(topFour.count) books")
                    .font(.system(size: 11))
                    .foregroundColor(.secondary)
                    .lineLimit(1)
            }
            .frame(width: 96)

            Divider()

            VStack(alignment: .leading, spacing: 6) {
                if topFour.isEmpty {
                    Text(entry.diagnostic != nil ? "Widget setup" : "No reading time yet")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundColor(.primary)
                    Text(entry.diagnostic ?? "Open a book to start building your reading summary.")
                        .font(.system(size: 11))
                        .foregroundColor(.secondary)
                        .lineLimit(4)
                } else {
                    ForEach(Array(topFour.enumerated()), id: \.offset) { index, book in
                        if let url = WidgetConfig.resumeURL(for: book.folderPath) {
                            Link(destination: url) {
                                bookRow(index: index, book: book)
                            }
                        } else {
                            bookRow(index: index, book: book)
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private func bookRow(index: Int, book: BookTimeEntry) -> some View {
        let ratio = min(max(Double(book.totalSeconds) / maxSeconds, 0), 1)
        return VStack(alignment: .leading, spacing: 2) {
            HStack(alignment: .center, spacing: 4) {
                Text("\(index + 1).")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundColor(WidgetConfig.accentColor)
                    .widgetAccentableIfAvailable()
                Text(book.title.isEmpty ? "Untitled" : book.title)
                    .font(.system(size: 12, weight: .medium))
                    .foregroundColor(.primary)
                    .lineLimit(1)
                Spacer(minLength: 4)
                Text(WidgetConfig.formatDuration(book.totalSeconds))
                    .font(.system(size: 11, weight: .medium))
                    .monospacedDigitIfAvailable()
                    .foregroundColor(.secondary)
                    .lineLimit(1)
            }

            ProgressView(value: ratio)
                .widgetTintIfAvailable(WidgetConfig.accentColor)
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
        .description("Total reading time and your top 4 books.")
        .supportedFamilies([.systemSmall, .systemMedium])
    }
}
