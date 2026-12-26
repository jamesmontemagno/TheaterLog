import SwiftUI
import TheaterLogCore
import UIKit

extension Color {
    static let cinemaBlack = Color(red: 0.035, green: 0.04, blue: 0.06)
    static let cinemaGold = Color(red: 1, green: 0.76, blue: 0.36)
}

enum AppTheme: String, CaseIterable {
    case automatic
    case light
    case midnight
    case retroWeb

    static let preferenceKey = "appearanceTheme"
    @MainActor static let preferences: UserDefaults = {
        #if DEBUG
        if ProcessInfo.processInfo.arguments.contains("-ui-testing") {
            return UserDefaults(suiteName: "com.refractored.theaterlog.ui-tests.appearance")!
        }
        #endif
        return .standard
    }()

    var isRetro: Bool { self == .retroWeb }
    var preferredColorScheme: ColorScheme? {
        switch self {
        case .automatic: nil
        case .light: .light
        case .midnight, .retroWeb: .dark
        }
    }
    var name: String {
        switch self {
        case .automatic: "Automatic"
        case .light: "Light"
        case .midnight: "Dark"
        case .retroWeb: "Retro Web ’98"
        }
    }
    var tagline: String {
        switch self {
        case .automatic: "Follows your device's Light and Dark appearance"
        case .light: "Warm ivory and gold, with the lights up"
        case .midnight: "Midnight Marquee, with the lights down"
        case .retroWeb: "Neon on a starfield, like your first GeoCities homepage"
        }
    }
    private func adaptive(light: UIColor, dark: UIColor) -> Color {
        switch self {
        case .light: Color(uiColor: light)
        case .midnight, .retroWeb: Color(uiColor: dark)
        case .automatic:
            Color(uiColor: UIColor { traits in
                (traits.userInterfaceStyle == .dark ? dark : light).resolvedColor(with: traits)
            })
        }
    }
    var canvas: Color {
        isRetro ? Color(red: 0, green: 0, blue: 32 / 255) :
            adaptive(light: UIColor(red: 1, green: 0.984, blue: 0.957, alpha: 1),
                     dark: UIColor(red: 0.035, green: 0.04, blue: 0.06, alpha: 1))
    }
    var accent: Color {
        isRetro ? .yellow :
            adaptive(light: UIColor(red: 0.451, green: 0.290, blue: 0, alpha: 1),
                     dark: UIColor(red: 1, green: 0.76, blue: 0.36, alpha: 1))
    }
    var secondary: Color { isRetro ? Color(red: 127 / 255, green: 1, blue: 1) : .secondary }
    var heading: Color { isRetro ? Color(red: 1, green: 102 / 255, blue: 1) : accent }
    var surface: Color {
        isRetro ? Color(red: 0, green: 0, blue: 80 / 255) :
            adaptive(light: .secondarySystemGroupedBackground, dark: .white.withAlphaComponent(0.045))
    }
    var border: Color {
        isRetro ? Color(white: 0.75) :
            adaptive(light: .separator, dark: .white.withAlphaComponent(0.08))
    }
    var outline: Color {
        isRetro ? Color(red: 51 / 255, green: 1, blue: 51 / 255) :
            adaptive(light: .separator, dark: .white.withAlphaComponent(0.12))
    }
    func radius(_ value: CGFloat) -> CGFloat { isRetro ? 0 : value }
    func bodyFont(_ style: Font.TextStyle) -> Font { .system(style, design: isRetro ? .serif : .default) }
    func labelFont(_ style: Font.TextStyle) -> Font { .system(style, design: isRetro ? .monospaced : .default) }
}

private struct AppThemeKey: EnvironmentKey {
    static let defaultValue = AppTheme.automatic
}

extension EnvironmentValues {
    var appTheme: AppTheme {
        get { self[AppThemeKey.self] }
        set { self[AppThemeKey.self] = newValue }
    }
}

struct TheaterBackground: View {
    @Environment(\.appTheme) private var theme

    var body: some View {
        theme.canvas
            .overlay {
                if theme.isRetro {
                    Canvas { context, size in
                        let tile: CGFloat = 48
                        let colors: [Color] = [.white, .white, Color(red: 1, green: 1, blue: 0.6),
                                               Color(red: 0.6, green: 1, blue: 1),
                                               Color(red: 1, green: 0.7, blue: 1)]
                        for row in 0..<Int(ceil(size.height / tile)) {
                            for column in 0..<Int(ceil(size.width / tile)) {
                                var seed = UInt32(truncatingIfNeeded: column) &* 374_761_393 &+
                                    UInt32(truncatingIfNeeded: row) &* 668_265_263
                                seed = (seed ^ (seed >> 13)) &* 1_274_126_177
                                seed ^= seed >> 16
                                if seed & 3 == 0 { continue }
                                let x = CGFloat(column) * tile + CGFloat((seed >> 4) & 255) / 255 * tile
                                let y = CGFloat(row) * tile + CGFloat((seed >> 12) & 255) / 255 * tile
                                let bright = (seed >> 20) & 15 == 0
                                let color = colors[Int(seed >> 24) % colors.count].opacity(bright ? 0.95 : 0.45)
                                context.fill(Path(CGRect(x: x, y: y, width: bright ? 7 : 1.5, height: 1.5)), with: .color(color))
                                if bright {
                                    context.fill(Path(CGRect(x: x + 3, y: y - 3, width: 1.5, height: 7)), with: .color(color))
                                }
                            }
                        }
                    }
                    .accessibilityHidden(true)
                    .allowsHitTesting(false)
                }
            }
            .ignoresSafeArea()
    }
}

extension View {
    func theaterContentColors(theme: AppTheme) -> some View {
        tint(theme.accent)
            .foregroundStyle(AnyShapeStyle(Color.primary), AnyShapeStyle(theme.secondary),
                             theme.isRetro ? AnyShapeStyle(theme.secondary) : AnyShapeStyle(.tertiary))
    }

    func theaterBackground() -> some View {
        background { TheaterBackground() }
    }

    func theaterFormBackground(theme: AppTheme) -> some View {
        background {
            if theme.isRetro { TheaterBackground() }
        }
    }

    /// Adds a Done button above the keyboard and lets a scroll drag it away. Apply once per navigation stack;
    /// SwiftUI repeats keyboard toolbar items declared at several levels.
    func keyboardDismissible() -> some View {
        scrollDismissesKeyboard(.interactively)
            .toolbar {
                ToolbarItemGroup(placement: .keyboard) {
                    Spacer()
                    Button("Done") {
                        UIApplication.shared.sendAction(#selector(UIResponder.resignFirstResponder), to: nil, from: nil, for: nil)
                    }
                    .accessibilityIdentifier("dismissKeyboard")
                }
            }
    }

    @ViewBuilder func theaterPrimaryButton(theme: AppTheme) -> some View {
        if theme.isRetro {
            buttonStyle(RetroPrimaryButtonStyle())
        } else {
            buttonStyle(.glassProminent)
        }
    }
}

private struct RetroPrimaryButtonStyle: ButtonStyle {
    @Environment(\.isEnabled) private var isEnabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(.body, design: .monospaced).weight(.bold))
            .foregroundStyle(Color(red: 0, green: 0, blue: 0.5))
            .frame(minHeight: 44)
            .padding(.horizontal, 16)
            .background(Color(white: 0.75))
            .overlay(Rectangle().strokeBorder(.white, lineWidth: 2))
            .opacity(isEnabled ? (configuration.isPressed ? 0.7 : 1) : 0.5)
    }
}

struct TheaterOverline: View {
    @Environment(\.appTheme) private var theme
    let text: String

    var body: some View {
        Text(theme.isRetro ? "★ \(text) ★" : text)
            .font(theme.isRetro ? .system(.caption, design: .monospaced).bold() : .caption.bold())
            .tracking(2)
            .foregroundStyle(theme.heading)
            .accessibilityLabel(text)
            .accessibilityAddTraits(.isHeader)
    }
}

@MainActor enum ArtworkLoader {
    private static let cache = URLCache(memoryCapacity: 32 * 1_024 * 1_024, diskCapacity: 128 * 1_024 * 1_024, diskPath: "posters")
    private static var session: URLSession = makeSession()
    private static func makeSession() -> URLSession {
        let configuration = URLSessionConfiguration.default
        configuration.urlCache = cache
        configuration.requestCachePolicy = .returnCacheDataElseLoad
        configuration.timeoutIntervalForRequest = 20
        return URLSession(configuration: configuration)
    }
    static func data(_ url: URL) async throws -> Data {
        let (data, response) = try await session.data(from: url)
        guard let response = response as? HTTPURLResponse, response.statusCode == 200,
              data.count <= 12 * 1_024 * 1_024 else { throw URLError(.badServerResponse) }
        return data
    }
    static func clear() {
        session.invalidateAndCancel()
        cache.removeAllCachedResponses()
        session = makeSession()
    }
}

struct MovieArtwork: View {
    @Environment(\.appTheme) private var theme
    let movie: Movie
    var backdrop = false
    @State private var image: UIImage?
    var body: some View {
        GeometryReader { geometry in
            ZStack {
                LinearGradient(colors: [theme.isRetro ? Color(red: 0.25, green: 0, blue: 0.5) : .indigo.opacity(0.5),
                                        theme.canvas], startPoint: .topLeading, endPoint: .bottomTrailing)
                if let image {
                    Image(uiImage: image).resizable().scaledToFill()
                } else {
                    Image(systemName: "film.stack").font(.largeTitle).foregroundStyle(theme.secondary)
                }
            }
            .frame(width: geometry.size.width, height: geometry.size.height)
            .clipped()
        }
        .accessibilityHidden(true)
        .task(id: movie.artworkURL(backdrop: backdrop)) {
            image = nil
            guard let url = movie.artworkURL(backdrop: backdrop),
                  let data = try? await ArtworkLoader.data(url), !Task.isCancelled else { return }
            image = UIImage(data: data)
        }
    }
}

struct PosterCard: View {
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize
    @Environment(\.appTheme) private var theme
    let movie: Movie
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            MovieArtwork(movie: movie)
                .aspectRatio(2.0 / 3.0, contentMode: .fit)
                .clipShape(.rect(cornerRadius: theme.radius(16)))
                .overlay(RoundedRectangle(cornerRadius: theme.radius(16)).stroke(theme.isRetro ? theme.outline : theme.border, lineWidth: theme.isRetro ? 2 : 1))
            Text(movie.title).font(theme.bodyFont(.subheadline).weight(.semibold))
                .lineLimit(dynamicTypeSize.isAccessibilitySize ? nil : 2)
            Text(movie.year).font(theme.labelFont(.caption)).foregroundStyle(theme.secondary)
        }
        .foregroundStyle(.primary)
        .accessibilityElement(children: .combine)
    }
}

struct DiaryOpeningStatus: View {
    @Environment(\.appTheme) private var theme

    var body: some View {
        VStack(spacing: 18) {
            Image(systemName: "ticket.fill")
                .font(.system(.largeTitle).weight(.semibold))
                .imageScale(.large)
                .foregroundStyle(theme.accent)
                .accessibilityHidden(true)
            ProgressView {
                Text("Opening your diary…").foregroundStyle(.primary)
            }
            .tint(theme.accent)
        }
        .multilineTextAlignment(.center)
        .padding(24)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .theaterBackground()
    }
}

struct LoadingStatus: View {
    @Environment(\.appTheme) private var theme
    let title: LocalizedStringKey
    let systemImage: String

    init(_ title: LocalizedStringKey, systemImage: String) {
        self.title = title
        self.systemImage = systemImage
    }

    var body: some View {
        HStack(spacing: 10) {
            Image(systemName: systemImage).foregroundStyle(theme.accent)
            Text(title).foregroundStyle(theme.secondary)
            ProgressView().tint(theme.accent)
        }
        .font(.subheadline)
        .accessibilityRepresentation { ProgressView(title) }
    }
}

struct StatusStrip: View {
    @Environment(\.appTheme) private var theme
    let text: String
    let icon: String
    var body: some View {
        Label(text, systemImage: icon)
            .font(theme.labelFont(.caption)).foregroundStyle(theme.accent)
            .frame(maxWidth: .infinity).padding(8)
            .background(.ultraThinMaterial)
    }
}

struct RatingLabel: View {
    @Environment(\.appTheme) private var theme
    let halfStars: Int?
    var body: some View {
        if let stars = DiaryMath.stars(halfStars) {
            Label(stars.formatted(.number.precision(.fractionLength(1))), systemImage: "star.fill")
                .font(.subheadline.weight(.semibold)).foregroundStyle(theme.accent)
                .accessibilityLabel("\(stars.formatted()) out of 5 stars")
        }
    }
}

private enum ReviewTextHeight: Hashable {
    case collapsed
    case full
}

private struct ReviewMeasurementKey: Hashable {
    let itemID: String
    let height: ReviewTextHeight
}

private struct ReviewTextHeightsPreferenceKey: PreferenceKey {
    static let defaultValue: [ReviewMeasurementKey: CGFloat] = [:]
    static func reduce(value: inout [ReviewMeasurementKey: CGFloat], nextValue: () -> [ReviewMeasurementKey: CGFloat]) {
        value.merge(nextValue(), uniquingKeysWith: { _, next in next })
    }
}

struct FeedCard: View {
    @Environment(\.appTheme) private var theme
    let item: FeedItem
    var allowsReviewExpansion = false
    /// When false the caller supplies the card background, so reactions can sit outside a navigation link.
    var framed = true
    /// In lists, opens the movie when the summary is tapped. The review toggle then sits below the summary, outside
    /// that button, so the two never compete for the same tap.
    var onOpen: (() -> Void)? = nil
    @State private var isReviewExpanded = false
    @State private var reviewHeights: [ReviewMeasurementKey: CGFloat] = [:]
    private var reviewIsTruncated: Bool {
        guard let collapsed = reviewHeights[ReviewMeasurementKey(itemID: item.id, height: .collapsed)],
              let full = reviewHeights[ReviewMeasurementKey(itemID: item.id, height: .full)] else { return false }
        return full > collapsed + 1
    }
    private var showsReviewToggle: Bool { allowsReviewExpansion && (reviewIsTruncated || isReviewExpanded) }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            if let onOpen {
                Button(action: onOpen) { summary.contentShape(.rect) }
                    .buttonStyle(.plain)
                    .accessibilityHint("Opens movie details")
                if showsReviewToggle {
                    // Aligned with the review text: card padding, poster width and spacing.
                    reviewToggle.padding(.leading, 16 + 94 + 16).padding(.bottom, 12).padding(.top, -8)
                }
            } else {
                summary
            }
        }
        .onPreferenceChange(ReviewTextHeightsPreferenceKey.self) { reviewHeights = $0 }
        .background(framed ? theme.surface : .clear, in: .rect(cornerRadius: theme.radius(22)))
        .overlay {
            if framed && theme.isRetro {
                Rectangle().strokeBorder(theme.border, lineWidth: 2)
            }
        }
        .foregroundStyle(.primary)
    }

    private var reviewToggle: some View {
        Button(isReviewExpanded ? "Show less" : "Read full review") {
            isReviewExpanded.toggle()
        }
        .font(.caption.weight(.semibold))
        .accessibilityIdentifier("expand-review-\(item.id)")
    }

    private var summary: some View {
        HStack(alignment: .top, spacing: 16) {
            MovieArtwork(movie: item.movie)
                .frame(width: 94, height: 141).clipShape(.rect(cornerRadius: theme.radius(12)))
            VStack(alignment: .leading, spacing: 8) {
                Text(item.displayName).font(theme.labelFont(.caption).weight(.bold)).foregroundStyle(theme.accent)
                Text(item.movie.title).font(theme.bodyFont(.headline))
                HStack {
                    if let reaction = item.reaction { Text("\(reaction.symbol) \(reaction.title)").font(.subheadline) }
                    RatingLabel(halfStars: item.ratingHalfStars)
                }
                if let review = item.review, !review.isEmpty {
                    Text(review).font(theme.bodyFont(.subheadline)).foregroundStyle(theme.secondary)
                        .lineLimit(allowsReviewExpansion && isReviewExpanded ? nil : 3)
                        .background {
                            if allowsReviewExpansion {
                                Text(review).font(theme.bodyFont(.subheadline)).lineLimit(3)
                                    .fixedSize(horizontal: false, vertical: true)
                                    .hidden().accessibilityHidden(true)
                                    .background {
                                        GeometryReader { geometry in
                                            Color.clear.preference(
                                                key: ReviewTextHeightsPreferenceKey.self,
                                                value: [ReviewMeasurementKey(itemID: item.id, height: .collapsed): geometry.size.height]
                                            )
                                        }
                                    }
                            }
                        }
                        .overlay {
                            if allowsReviewExpansion {
                                Text(review).font(theme.bodyFont(.subheadline)).fixedSize(horizontal: false, vertical: true)
                                    .hidden().accessibilityHidden(true)
                                    .background {
                                        GeometryReader { geometry in
                                            Color.clear.preference(
                                                key: ReviewTextHeightsPreferenceKey.self,
                                                value: [ReviewMeasurementKey(itemID: item.id, height: .full): geometry.size.height]
                                            )
                                        }
                                    }
                            }
                        }
                    if onOpen == nil && showsReviewToggle { reviewToggle }
                }
                Text(item.seenDate, format: .dateTime.month(.abbreviated).day().year())
                    .font(theme.labelFont(.caption))
                    .foregroundStyle(theme.isRetro ? AnyShapeStyle(theme.secondary) : AnyShapeStyle(.tertiary))
                if let location = item.location {
                    Label(location, systemImage: "mappin").font(theme.labelFont(.caption)).foregroundStyle(theme.secondary)
                }
            }
            Spacer(minLength: 0)
        }
        .padding(16)
    }
}

/// A shared visit with the circle's emoji reactions on the left, a Reply button on the right, and the reply thread
/// beneath. Reactions and replies stay outside any navigation link.
struct CircleFeedCard<Header: View>: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    let item: FeedItem
    let audience: UUID
    var onReactionsChange: (([FeedReaction]) -> Void)? = nil
    /// Set on the movie page, whose reviews live outside the cached feed; it also shows every reply.
    var onCommentsChange: (([FeedComment]) -> Void)? = nil
    @ViewBuilder var header: () -> Header
    @State private var draft = ReplyDraft()
    @State private var isComposing = false
    @State private var isReplying = false

    var body: some View {
        let me = model.identityId
        let canReply = me != nil && model.group != nil && model.isAuthenticated
        let hasReactions = !FeedReactions.groups(item.reactions, me: me).isEmpty
        VStack(alignment: .leading, spacing: 0) {
            header()
            if canReply || hasReactions || !item.comments.isEmpty {
                VStack(alignment: .leading, spacing: 10) {
                    HStack(alignment: .top, spacing: 8) {
                        ReactionBar(item: item, audience: audience, onChange: onReactionsChange)
                        Spacer(minLength: 0)
                        if canReply { replyButton(mine: item.identityId == me) }
                    }
                    ReplyThread(item: item, audience: audience, showsAll: onCommentsChange != nil, onChange: onCommentsChange)
                }
                .padding(.horizontal, 16).padding(.bottom, 14)
            }
        }
        .background(theme.surface, in: .rect(cornerRadius: theme.radius(22)))
        .overlay {
            if theme.isRetro { Rectangle().strokeBorder(theme.border, lineWidth: 2) }
        }
        .alert(replyTitle(mine: item.identityId == me), isPresented: $isComposing) {
            TextField("Write a reply", text: $draft.text)
                .accessibilityIdentifier("reply-text-\(item.id)")
            Button("Reply") { sendReply() }
            Button("Cancel", role: .cancel) {}
        } message: {
            Text(item.movie.title)
        }
    }

    private func replyTitle(mine: Bool) -> String {
        mine ? "Reply to your visit" : "Reply to \(item.displayName)"
    }

    private func replyButton(mine: Bool) -> some View {
        Button { isComposing = true } label: {
            Label("Reply", systemImage: "arrowshape.turn.up.left")
                .font(.subheadline.weight(.semibold))
                .padding(.horizontal, 12).padding(.vertical, 6)
                .background(theme.surface, in: .rect(cornerRadius: theme.radius(1_000)))
        }
        .buttonStyle(.plain)
        .foregroundStyle(theme.accent)
        .disabled(isReplying)
        .accessibilityLabel(mine ? replyTitle(mine: true) : "\(replyTitle(mine: false))'s visit")
        .accessibilityIdentifier("reply-\(item.id)")
    }

    private func sendReply() {
        guard !isReplying, audience == model.circleEpoch else { return }
        guard let body = FeedComments.normalize(draft.text) else {
            if !draft.text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                model.errorMessage = "Replies can contain up to \(FeedComments.maxLength) characters."
            }
            return
        }
        let commentId = draft.commentId(for: body)
        isReplying = true
        let original = item.comments
        if let me = model.identityId {
            let name = model.group?.members.first { $0.identityId == me }?.displayName ?? "You"
            onCommentsChange?(FeedComments.inserting(
                FeedComment(id: commentId, identityId: me, displayName: name, text: body, createdAt: .now), into: original))
        }
        Task {
            guard audience == model.circleEpoch else { return }
            let result = await model.comment(on: item, text: body, commentId: commentId)
            guard audience == model.circleEpoch else { return }
            if result != nil { draft.sent(commentId) }
            onCommentsChange?(result ?? original)
            isReplying = false
        }
    }
}

/// Replies on a shared visit, oldest first, beside a thin rule. Lists show the newest few with a toggle for the rest;
/// the movie page shows every reply. You can delete your own replies and any reply on your own visit.
struct ReplyThread: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    let item: FeedItem
    let audience: UUID
    var showsAll = false
    var onChange: (([FeedComment]) -> Void)? = nil
    @State private var isExpanded = false
    @State private var pendingDelete: FeedComment?
    @State private var isDeleting = false

    var body: some View {
        let me = model.identityId
        let comments = item.comments
        if !comments.isEmpty {
            VStack(alignment: .leading, spacing: 10) {
                if !showsAll && comments.count > FeedComments.collapsed {
                    let toggleTitle: String = isExpanded ? "Show fewer replies" : "View all \(comments.count) replies"
                    Button(toggleTitle) { isExpanded.toggle() }
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(theme.accent)
                        .accessibilityIdentifier("toggle-replies-\(item.id)")
                }
                ForEach(FeedComments.visible(comments, expanded: showsAll || isExpanded)) { comment in
                    row(comment, me: me)
                }
            }
            .padding(.leading, 14)
            .overlay(alignment: .leading) {
                RoundedRectangle(cornerRadius: theme.radius(1)).fill(theme.outline).frame(width: 2).accessibilityHidden(true)
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel("Replies")
            .confirmationDialog("Delete reply?", isPresented: Binding(
                get: { pendingDelete != nil }, set: { if !$0 { pendingDelete = nil } }
            ), titleVisibility: .visible, presenting: pendingDelete) { comment in
                Button("Delete", role: .destructive) { delete(comment) }
            } message: { _ in
                Text("It will be removed for everyone in your circle.")
            }
        }
    }

    private func row(_ comment: FeedComment, me: String?) -> some View {
        let author = FeedComments.author(comment, me: me)
        let label: String = comment.identityId == me ? "Your reply: \(comment.text)" : "\(author) replied: \(comment.text)"
        let deleteLabel: String = comment.identityId == me ? "Delete your reply" : "Delete \(comment.displayName)'s reply"
        return HStack(alignment: .top, spacing: 8) {
            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 8) {
                    Text(author).font(theme.labelFont(.caption).weight(.bold)).foregroundStyle(theme.accent)
                    Text(FeedComments.age(comment.createdAt, now: .now)).font(.caption).foregroundStyle(.secondary)
                }
                Text(comment.text).font(theme.bodyFont(.subheadline)).fixedSize(horizontal: false, vertical: true)
            }
            .accessibilityElement(children: .ignore)
            .accessibilityLabel(label)
            Spacer(minLength: 0)
            if FeedComments.canDelete(comment, on: item, me: me) && model.isAuthenticated {
                Button { pendingDelete = comment } label: {
                    Image(systemName: "trash").font(.caption).frame(width: 44, height: 44).contentShape(.rect)
                }
                .padding(.vertical, -10).padding(.trailing, -12)
                .buttonStyle(.borderless)
                .foregroundStyle(.secondary)
                .disabled(isDeleting)
                .accessibilityLabel(deleteLabel)
                .accessibilityIdentifier("delete-reply-\(comment.id)")
            }
        }
    }

    private func delete(_ comment: FeedComment) {
        guard !isDeleting, audience == model.circleEpoch else { return }
        isDeleting = true
        let original = item.comments
        onChange?(FeedComments.removing(comment.id, from: original))
        Task {
            guard audience == model.circleEpoch else { return }
            let result = await model.deleteComment(comment, on: item)
            guard audience == model.circleEpoch else { return }
            onChange?(result ?? original)
            isDeleting = false
        }
    }
}

/// One chip per emoji with its count, the names of everyone who reacted, and a picker on friends' visits.
/// Tapping your current emoji clears it; tapping another swaps to it.
struct ReactionBar: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    let item: FeedItem
    let audience: UUID
    var onChange: (([FeedReaction]) -> Void)? = nil
    @State private var isSending = false

    var body: some View {
        let me = model.identityId
        let groups = FeedReactions.groups(item.reactions, me: me)
        let canReact = me != nil && item.identityId != me && model.group != nil && model.isAuthenticated
        if !groups.isEmpty || canReact {
            VStack(alignment: .leading, spacing: 6) {
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 8) {
                        ForEach(groups) { group in chip(group, canReact: canReact) }
                        if canReact { picker(mine: FeedReactions.mine(item.reactions, me: me), compact: !groups.isEmpty) }
                    }
                }
                .scrollBounceBehavior(.basedOnSize)
                if !groups.isEmpty {
                    Text(groups.map { "\($0.kind.emoji) \($0.names.joined(separator: ", "))" }.joined(separator: " · "))
                        .font(.caption).foregroundStyle(.secondary)
                        .accessibilityHidden(true)
                }
            }
            .accessibilityElement(children: .contain)
            .accessibilityLabel("Reactions")
        }
    }

    @ViewBuilder private func chip(_ group: ReactionGroup, canReact: Bool) -> some View {
        let label = Text("\(group.kind.emoji) \(group.count)").font(.subheadline.weight(.semibold))
            .padding(.horizontal, 12).padding(.vertical, 6)
            .background(group.isMine ? theme.accent.opacity(0.15) : theme.surface,
                        in: .rect(cornerRadius: theme.radius(1_000)))
            .overlay(RoundedRectangle(cornerRadius: theme.radius(1_000)).strokeBorder(group.isMine ? theme.accent : theme.outline))
        let description = group.isMine ? "\(group.accessibilityLabel). Your reaction" : group.accessibilityLabel
        if canReact {
            Button { send(group.kind) } label: { label }
                .buttonStyle(.plain).disabled(isSending)
                .accessibilityLabel(description)
                .accessibilityHint(group.isMine ? "Removes your reaction" : "Reacts with \(group.kind.title)")
                .accessibilityIdentifier("reaction-\(item.id)-\(group.kind.rawValue)")
        } else {
            label.accessibilityElement(children: .ignore).accessibilityLabel(description)
        }
    }

    private func picker(mine: ReactionKind?, compact: Bool) -> some View {
        Menu {
            ForEach(ReactionKind.allCases) { kind in
                Button { send(kind) } label: {
                    if kind == mine { Label("\(kind.emoji) \(kind.title)", systemImage: "checkmark") }
                    else { Text("\(kind.emoji) \(kind.title)") }
                }
            }
        } label: {
            SwiftUI.Group {
                if compact { Image(systemName: "face.smiling") }
                else { Label("React", systemImage: "face.smiling") }
            }
            .font(.subheadline.weight(.semibold))
            .padding(.horizontal, 12).padding(.vertical, 6)
            .background(theme.surface, in: .rect(cornerRadius: theme.radius(1_000)))
        }
        .disabled(isSending)
        .accessibilityLabel("React to \(item.displayName)'s visit")
        .accessibilityIdentifier("react-\(item.id)")
    }

    private func send(_ kind: ReactionKind) {
        guard !isSending, let me = model.identityId, audience == model.circleEpoch else { return }
        isSending = true
        let original = item.reactions
        let name = model.group?.members.first { $0.identityId == me }?.displayName ?? "You"
        onChange?(FeedReactions.applying(FeedReactions.toggle(original, me: me, kind: kind), to: original, me: me, displayName: name))
        Task {
            guard audience == model.circleEpoch else { return }
            let result = await model.react(to: item, with: kind)
            guard audience == model.circleEpoch else { return }
            onChange?(result ?? original)
            isSending = false
        }
    }
}

struct TMDBAttribution: View {
    var body: some View {
        VStack(spacing: 6) {
            Text("Movie metadata & artwork by TMDB").font(.caption.weight(.semibold))
            Text("This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.")
                .font(.caption2).multilineTextAlignment(.center)
            Link("Visit The Movie Database", destination: URL(string: "https://www.themoviedb.org")!)
                .font(.caption)
        }
        .foregroundStyle(.secondary).frame(maxWidth: .infinity).padding()
    }
}
