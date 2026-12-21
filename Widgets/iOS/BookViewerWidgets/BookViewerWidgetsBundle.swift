import SwiftUI
import WidgetKit

@main
struct BookViewerWidgetsBundle: WidgetBundle {
    var body: some Widget {
        ContinueReadingWidget()
        ReadingTimeWidget()
    }
}
