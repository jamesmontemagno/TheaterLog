import SwiftUI
import TheaterLogCore
import UniformTypeIdentifiers
import AVFoundation
import os

/// Year in review ("Wrapped") for your diary or the active circle, told as full-screen story cards. Numbers roll up,
/// month bars grow, posters pop in and rows slide in over a glowing backdrop, with emoji confetti on the first and last
/// card. Swipe or tap the right side for the next card, the left side to go back. Motion is skipped with Reduce Motion.
struct WrappedView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    let kind: WrappedKind
    @State private var year: Int?
    @State private var slides: [WrappedSlide] = []
    @State private var index = 0
    @State private var phase = Phase.loading
    @State private var attempt = 0
    @State private var refreshRequested = false
    @State private var hasAppeared = false
    @StateObject private var music = WrappedMusic()

    private enum Phase: Equatable { case loading, choose, ready, failed(String) }

    private struct LoadKey: Hashable {
        let year: Int
        let circle: UUID?
        let attempt: Int
    }

    private var resolvedYear: Int {
        year ?? (kind == .diary ? WrappedPresentation.diaryStartYear(model.entries, now: .now)
                                : WrappedPresentation.defaultYear(.now))
    }

    private var yearChoices: [Int] {
        kind == .diary ? WrappedPresentation.diaryYears(model.entries, now: .now) : WrappedPresentation.circleYearChoices(.now)
    }

    private var circleName: String { model.group.map(model.directory.name) ?? "Your circle" }

    private var title: String {
        kind == .diary ? "Your \(String(resolvedYear)) Wrapped" : "\(circleName) · \(String(resolvedYear)) Wrapped"
    }

    private var current: WrappedSlide? { slides.indices.contains(index) ? slides[index] : nil }

    var body: some View {
        ZStack {
            WrappedBackdrop(index: phase == .ready ? index : 0, animated: !reduceMotion)
            VStack(spacing: 0) {
                header
                content.frame(maxHeight: .infinity)
                if phase == .ready { footer }
            }
        }
        .foregroundStyle(.white)
        .environment(\.colorScheme, .dark)
        .task(id: LoadKey(year: resolvedYear, circle: kind == .circle ? model.circleEpoch : nil, attempt: attempt)) {
            await load()
        }
        .onChange(of: index) { _, position in
            guard slides.indices.contains(position) else { return }
            AccessibilityNotification.Announcement(slides[position].accessibilityText).post()
        }
        .onAppear {
            music.start()
            if hasAppeared { attempt += 1 }
            else { hasAppeared = true }
        }
        .onDisappear { music.stop() }
        .onReceive(NotificationCenter.default.publisher(for: AVAudioSession.interruptionNotification)) {
            music.interruption($0)
        }
    }

    private var header: some View {
        VStack(spacing: 12) {
            if phase == .ready && slides.count > 1 {
                HStack(spacing: 4) {
                    ForEach(slides.indices, id: \.self) { position in
                        Capsule().fill(.white.opacity(0.3)).frame(height: 4)
                            .overlay(alignment: .leading) {
                                GeometryReader { proxy in
                                    Capsule().fill(.white).frame(width: position <= index ? proxy.size.width : 0)
                                }
                            }
                            .clipShape(.capsule)
                    }
                }
                .animation(reduceMotion ? nil : .easeOut(duration: 0.45), value: index)
                .accessibilityHidden(true)
            }
            HStack(spacing: 4) {
                Text(title).font(.headline).lineLimit(1)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .accessibilityAddTraits(.isHeader)
                Menu {
                    Picker("Year", selection: Binding(get: { resolvedYear }, set: { year = $0 })) {
                        ForEach(yearChoices, id: \.self) { Text(String($0)).tag($0) }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Text(String(resolvedYear)).font(.subheadline.weight(.semibold))
                        Image(systemName: "chevron.down").font(.caption.weight(.bold))
                    }
                    .padding(.horizontal, 12).frame(minHeight: 36)
                    .background(.white.opacity(0.16), in: .capsule)
                }
                .accessibilityLabel("Year")
                .accessibilityValue(String(resolvedYear))
                .accessibilityIdentifier("wrappedYear")
                Button { music.toggle() } label: {
                    Image(systemName: music.isMuted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                        .font(.headline).frame(width: 44, height: 44)
                }
                .accessibilityLabel(music.isMuted ? "Unmute music" : "Mute music")
                .accessibilityIdentifier("wrappedMusic")
                if phase == .ready, let slide = current, !["empty", "noCircle"].contains(slide.id) {
                    ShareLink(item: WrappedShareImage(slide: slide, index: index, title: title),
                              preview: SharePreview(title, image: Image(systemName: "sparkles"))) {
                        Image(systemName: "square.and.arrow.up").font(.headline).frame(width: 44, height: 44)
                    }
                    .accessibilityLabel("Share this card")
                    .accessibilityIdentifier("shareWrapped")
                }
                Button { dismiss() } label: {
                    Image(systemName: "xmark").font(.headline).frame(width: 44, height: 44)
                }
                .accessibilityLabel("Close year in review")
                .accessibilityIdentifier("closeWrapped")
            }
        }
        .padding(.horizontal, 16).padding(.top, 8)
    }

    @ViewBuilder private var content: some View {
        switch phase {
        case .loading:
            WrappedStatus(emoji: "🎞️", title: "Rolling the credits…",
                          detail: "Adding up everything your circle shared this year.", showsProgress: true)
        case .choose:
            WrappedStatus(emoji: "🎞️", title: "Refresh your Wrapped?",
                          detail: "Your circle may have shared more since you last looked.") {
                Button("Refresh") { requestRefresh() }
                    .buttonStyle(.borderedProminent).tint(WrappedPalette.accent).foregroundStyle(.black)
                    .accessibilityIdentifier("refreshWrapped")
                Button("View previous") { showCached() }
                    .accessibilityIdentifier("useCachedWrapped")
            }
        case .failed(let message):
            WrappedStatus(emoji: model.isOnline ? "🎞️" : "📡",
                          title: model.isOnline ? "Couldn’t load this year" : "You’re offline", detail: message) {
                Button("Try again") { requestRefresh() }
                    .buttonStyle(.borderedProminent).tint(WrappedPalette.accent).foregroundStyle(.black)
                    .accessibilityIdentifier("retryWrapped")
                if model.cachedCircleWrapped(year: resolvedYear) != nil {
                    Button("View previous") { showCached() }
                        .accessibilityIdentifier("useCachedWrapped")
                }
            }
        case .ready:
            GeometryReader { proxy in
                TabView(selection: $index) {
                    ForEach(Array(slides.enumerated()), id: \.element.id) { position, slide in
                        WrappedCard(slide: slide, isCurrent: position == index)
                            .contentShape(.rect)
                            .onTapGesture(coordinateSpace: .local) { location in
                                step(location.x < proxy.size.width / 3 ? -1 : 1)
                            }
                            .tag(position)
                    }
                }
                .tabViewStyle(.page(indexDisplayMode: .never))
            }
        }
    }

    private var footer: some View {
        HStack {
            Button("Back", systemImage: "chevron.left") { step(-1) }
                .disabled(index == 0)
                .opacity(slides.count > 1 ? 1 : 0)
                .frame(minHeight: 44)
                .accessibilityIdentifier("wrappedPrevious")
            Spacer()
            if slides.count > 1 {
                Text("\(index + 1) of \(slides.count)").font(.caption.weight(.semibold)).foregroundStyle(.white.opacity(0.8))
            }
            Spacer()
            Button(index >= slides.count - 1 ? "Done" : "Next") {
                if index >= slides.count - 1 { dismiss() } else { step(1) }
            }
            .buttonStyle(.borderedProminent).tint(WrappedPalette.accent).foregroundStyle(.black)
            .accessibilityIdentifier("wrappedNext")
        }
        .padding(.horizontal, 20).padding(.vertical, 12)
    }

    private func step(_ delta: Int) {
        let target = index + delta
        guard slides.indices.contains(target) else { return }
        withAnimation(reduceMotion ? nil : .easeInOut(duration: 0.35)) { index = target }
    }

    private func show(_ next: [WrappedSlide]) {
        index = 0
        slides = next
        phase = .ready
    }

    private func requestRefresh() {
        refreshRequested = true
        attempt += 1
    }

    private func showCached() {
        guard let wrapped = model.cachedCircleWrapped(year: resolvedYear), model.group != nil else {
            requestRefresh()
            return
        }
        show(WrappedPresentation.slides(wrapped, kind: .circle, circleName: circleName, me: model.identityId))
    }

    private func load() async {
        let year = resolvedYear
        let refresh = refreshRequested
        refreshRequested = false
        let noCircle = [WrappedSlide(id: "noCircle", eyebrow: "Year in review", headline: "Choose a circle first",
                                     caption: "Pick an active circle to see the year you shared.")]
        if kind == .diary {
            show(WrappedPresentation.slides(WrappedPresentation.diary(model.entries, movies: model.movies, year: year), kind: .diary))
            return
        }
        guard let group = model.group else { show(noCircle); return }
        let name = model.directory.name(for: group)
        if !refresh, model.cachedCircleWrapped(year: year) != nil {
            phase = .choose
            return
        }
        phase = .loading
        do {
            guard let wrapped = try await model.circleWrapped(year: year) else { show(noCircle); return }
            guard !Task.isCancelled else { return }
            show(WrappedPresentation.slides(wrapped, kind: .circle, circleName: name, me: model.identityId))
        } catch is CancellationError {
            return
        } catch {
            guard !Task.isCancelled else { return }
            phase = .failed(error.localizedDescription)
        }
    }
}

@MainActor
private final class WrappedMusic: ObservableObject {
    @Published private(set) var isMuted = false

    private let logger = Logger(subsystem: Bundle.main.bundleIdentifier ?? "com.refractored.theaterlog", category: "WrappedMusic")
    private var player: AVAudioPlayer?
    private var previousAudioSession: (AVAudioSession.Category, AVAudioSession.Mode, AVAudioSession.CategoryOptions)?
    private var isActive = false
    private var isInterrupted = false
    private var mayResume = true

    func start() {
        isActive = true
        guard player == nil else { return }
        isInterrupted = false
        mayResume = true
        let session = AVAudioSession.sharedInstance()
        previousAudioSession = (session.category, session.mode, session.categoryOptions)
        do {
            try session.setCategory(.ambient, options: [.mixWithOthers])
            guard let url = Bundle.main.url(forResource: "wrapped-score", withExtension: "wav") else {
                logger.error("Wrapped soundtrack is missing from the app bundle")
                restoreAudioSession()
                return
            }
            let player = try AVAudioPlayer(contentsOf: url)
            player.numberOfLoops = -1
            player.volume = 0.45
            guard player.prepareToPlay(), isMuted || player.play() else {
                logger.error("Wrapped soundtrack playback could not start")
                restoreAudioSession()
                return
            }
            self.player = player
        } catch {
            logger.error("Could not start Wrapped soundtrack: \(error.localizedDescription, privacy: .public)")
            restoreAudioSession()
        }
    }

    func toggle() {
        isMuted.toggle()
        if isMuted { player?.pause() }
        else { resume() }
    }

    func interruption(_ notification: Notification) {
        guard isActive,
              let raw = notification.userInfo?[AVAudioSessionInterruptionTypeKey] as? UInt,
              let type = AVAudioSession.InterruptionType(rawValue: raw) else { return }
        switch type {
        case .began:
            isInterrupted = true
        case .ended:
            isInterrupted = false
            let options = notification.userInfo?[AVAudioSessionInterruptionOptionKey] as? UInt ?? 0
            mayResume = AVAudioSession.InterruptionOptions(rawValue: options).contains(.shouldResume)
            resume()
        @unknown default:
            break
        }
    }

    private func resume() {
        guard isActive, !isMuted, !isInterrupted, mayResume, let player else { return }
        do {
            try AVAudioSession.sharedInstance().setActive(true)
            if !player.play() { logger.error("Wrapped soundtrack playback could not resume") }
        } catch {
            logger.error("Could not resume Wrapped soundtrack: \(error.localizedDescription, privacy: .public)")
        }
    }

    func stop() {
        isActive = false
        player?.stop()
        player = nil
        restoreAudioSession()
    }

    private func restoreAudioSession() {
        guard let (category, mode, options) = previousAudioSession else { return }
        previousAudioSession = nil
        do {
            try AVAudioSession.sharedInstance().setCategory(category, mode: mode, options: options)
        } catch {
            logger.error("Could not restore the previous audio session: \(error.localizedDescription, privacy: .public)")
        }
    }
}

enum WrappedPalette {
    static let accent = Color(hex: 0xFFD166)
    /// Dark enough for white body text at 4.5:1 or better; the next card's colors fade in.
    static let backdrops: [(top: Color, bottom: Color, glow: Color)] = [
        (Color(hex: 0x120B2E), Color(hex: 0x4A1B7A), Color(hex: 0xFF5FA2)),
        (Color(hex: 0x071E33), Color(hex: 0x0E5A7E), Color(hex: 0x3DDCFF)),
        (Color(hex: 0x2A0A10), Color(hex: 0x7A1C2E), Color(hex: 0xFF8A5B)),
        (Color(hex: 0x1F1403), Color(hex: 0x6B4A0C), Color(hex: 0xFFD166)),
        (Color(hex: 0x0B2018), Color(hex: 0x1E5E43), Color(hex: 0x7CF29C)),
        (Color(hex: 0x1A0E2A), Color(hex: 0x6A2459), Color(hex: 0xC77DFF)),
        (Color(hex: 0x061A2B), Color(hex: 0x263F8C), Color(hex: 0x7AA2FF)),
        (Color(hex: 0x2B0F05), Color(hex: 0x7C3410), Color(hex: 0xFFB347))
    ]
    static func at(_ index: Int) -> (top: Color, bottom: Color, glow: Color) { backdrops[index % backdrops.count] }
}

private extension Color {
    init(hex: Int) {
        self.init(red: Double((hex >> 16) & 0xFF) / 255, green: Double((hex >> 8) & 0xFF) / 255, blue: Double(hex & 0xFF) / 255)
    }
}

/// The card's gradient with two soft glows that drift slowly.
struct WrappedBackdrop: View {
    let index: Int
    let animated: Bool
    @State private var drift = false

    var body: some View {
        let palette = WrappedPalette.at(index)
        ZStack {
            LinearGradient(colors: [palette.top, palette.bottom], startPoint: .top, endPoint: .bottom)
            Circle().fill(palette.glow.opacity(0.45)).frame(width: 320, height: 320).blur(radius: 70)
                .offset(x: drift ? 150 : 100, y: drift ? -250 : -300)
            Circle().fill(WrappedPalette.accent.opacity(0.22)).frame(width: 360, height: 360).blur(radius: 80)
                .offset(x: drift ? -160 : -110, y: drift ? 330 : 280)
        }
        .ignoresSafeArea()
        .animation(animated ? .easeInOut(duration: 0.45) : nil, value: index)
        .accessibilityHidden(true)
        .onAppear {
            guard animated else { return }
            withAnimation(.easeInOut(duration: 6).repeatForever(autoreverses: true)) { drift = true }
        }
    }
}

private struct WrappedStatus<Actions: View>: View {
    let emoji: String
    let title: String
    let detail: String
    var showsProgress = false
    @ViewBuilder var actions: () -> Actions

    init(emoji: String, title: String, detail: String, showsProgress: Bool = false,
         @ViewBuilder actions: @escaping () -> Actions) {
        self.emoji = emoji; self.title = title; self.detail = detail; self.showsProgress = showsProgress; self.actions = actions
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text(emoji).font(.system(size: 56)).accessibilityHidden(true)
            Text(title).font(.system(.largeTitle, design: .serif).bold())
            Text(detail).font(.title3).foregroundStyle(.white.opacity(0.82))
            if showsProgress { ProgressView().tint(WrappedPalette.accent).controlSize(.large) }
            actions()
        }
        .padding(28)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
        .accessibilityElement(children: .contain)
    }
}

extension WrappedStatus where Actions == EmptyView {
    init(emoji: String, title: String, detail: String, showsProgress: Bool = false) {
        self.init(emoji: emoji, title: title, detail: detail, showsProgress: showsProgress) { EmptyView() }
    }
}

/// One story card. Its pieces animate in each time it becomes the current card.
struct WrappedCard: View {
    let slide: WrappedSlide
    let isCurrent: Bool
    /// False when rendering a share image, which has no network posters, scrolling or motion.
    var live = true
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var shown = false
    @State private var count = 0

    private static let heroSlides: Set<String> = ["topRated", "mostWatched", "moments"]
    private static let countingSlides: Set<String> = ["intro", "places", "chatter"]
    private var motion: Bool { live && !reduceMotion }
    private var visible: Bool { !motion || shown }
    private var hasHero: Bool { Self.heroSlides.contains(slide.id) && slide.rows.first?.movie != nil }
    private var rows: [WrappedRow] { Array(slide.rows.dropFirst(hasHero ? 1 : 0).prefix(5)) }

    /// The headline's leading number and the text after it, for the roll-up ("42" + " visits").
    private var counted: (value: Int, rest: String)? {
        guard Self.countingSlides.contains(slide.id) else { return nil }
        let prefix = slide.headline.prefix { $0.isNumber || ",.\u{00A0}\u{202F} ".contains($0) }
        let number = prefix.trimmingCharacters(in: .whitespaces)
        let digits = number.filter(\.isNumber)
        guard let value = Int(digits), value > 1, !number.isEmpty else { return nil }
        return (value, String(slide.headline.dropFirst(number.count)))
    }

    var body: some View {
        Group {
            if live {
                ScrollView(showsIndicators: false) { stack }
            } else {
                stack.frame(maxHeight: .infinity, alignment: .top)
            }
        }
        .overlay {
            if isCurrent && motion && ["intro", "outro"].contains(slide.id) { WrappedConfetti() }
        }
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(slide.accessibilityText)
        .onChange(of: isCurrent, initial: true) { _, current in
            guard motion else { return }
            if current { play() } else { shown = false; count = 0 }
        }
    }

    private var stack: some View {
        VStack(alignment: .leading, spacing: 14) {
            hero.modifier(Entrance(shown: visible, delay: 0, style: .pop))
            Text(slide.eyebrow.uppercased()).font(.caption.weight(.bold)).tracking(1.5).foregroundStyle(WrappedPalette.accent)
                .modifier(Entrance(shown: visible, delay: 0.12, style: .rise))
            headline.modifier(Entrance(shown: visible, delay: 0.22, style: .pop))
            if let caption = slide.caption, !caption.isEmpty {
                Text(caption).font(.title3.weight(.medium)).foregroundStyle(.white.opacity(0.85))
                    .modifier(Entrance(shown: visible, delay: 0.32, style: .rise))
            }
            if let months = slide.months, months.count == 12 {
                WrappedMonthChart(months: months, shown: visible, animated: motion)
            }
            if !rows.isEmpty {
                VStack(alignment: .leading, spacing: 12) {
                    ForEach(Array(rows.enumerated()), id: \.offset) { offset, row in
                        WrappedRowView(row: row, rank: offset + (hasHero ? 2 : 1), slideId: slide.id, posters: live)
                            .modifier(Entrance(shown: visible, delay: 0.45 + Double(offset) * 0.08, style: .slide))
                    }
                }
                .padding(.top, 8)
            }
        }
        .padding(.horizontal, 28).padding(.top, 24).padding(.bottom, 56)
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    @ViewBuilder private var hero: some View {
        if hasHero, live, let movie = slide.rows.first?.movie {
            MovieArtwork(movie: movie).frame(width: 120, height: 180).clipShape(.rect(cornerRadius: 16))
                .shadow(color: .black.opacity(0.5), radius: 18, y: 10)
        } else if let emoji = emoji {
            Text(emoji).font(.system(size: 64))
        }
    }

    private var emoji: String? {
        switch slide.id {
        case "intro": "🎬"
        case "places": "📍"
        case "topRated": "🏆"
        case "mostWatched": "🔁"
        case "members": "👑"
        case "genres": "🎭"
        case "feelings": "💛"
        case "chatter": "💬"
        case "moments": "🗓️"
        case "outro": "🎉"
        case "empty", "noCircle": "🎞️"
        default: nil
        }
    }

    @ViewBuilder private var headline: some View {
        let size: CGFloat = ["intro", "months", "places", "chatter"].contains(slide.id) ? 56 : 40
        if let counted {
            Text("\((motion ? count : counted.value).formatted())\(counted.rest)")
                .font(.system(size: size, weight: .bold, design: .serif))
                .contentTransition(.numericText(value: Double(motion ? count : counted.value)))
                .lineLimit(4).minimumScaleFactor(0.6)
        } else {
            Text(slide.headline).font(.system(size: size, weight: .bold, design: .serif))
                .lineLimit(4).minimumScaleFactor(0.6)
        }
    }

    private func play() {
        shown = false
        count = 0
        Task { @MainActor in
            try? await Task.sleep(for: .milliseconds(60))
            guard isCurrent else { return }
            shown = true
            if let counted {
                withAnimation(.easeOut(duration: 1.1).delay(0.25)) { count = counted.value }
            }
        }
    }
}

private struct Entrance: ViewModifier {
    enum Style { case rise, pop, slide }
    let shown: Bool
    let delay: Double
    let style: Style

    func body(content: Content) -> some View {
        content
            .opacity(shown ? 1 : 0)
            .scaleEffect(style == .pop && !shown ? 0.6 : 1, anchor: .leading)
            .offset(x: style == .slide && !shown ? 48 : 0, y: style == .rise && !shown ? 24 : 0)
            .animation(shown ? .spring(duration: 0.6, bounce: style == .pop ? 0.45 : 0.2).delay(delay) : nil, value: shown)
    }
}

private struct WrappedMonthChart: View {
    let months: [Int]
    let shown: Bool
    let animated: Bool

    var body: some View {
        let peak = max(months.max() ?? 0, 1)
        let symbols = Calendar.current.veryShortStandaloneMonthSymbols
        HStack(alignment: .bottom, spacing: 6) {
            ForEach(0..<12, id: \.self) { month in
                let busiest = months[month] == peak && months[month] > 0
                VStack(spacing: 6) {
                    Spacer(minLength: 0)
                    RoundedRectangle(cornerRadius: 6)
                        .fill(busiest ? WrappedPalette.accent : .white.opacity(0.35))
                        .frame(height: max(4, 150 * CGFloat(months[month]) / CGFloat(peak)))
                        .scaleEffect(x: 1, y: shown ? 1 : 0, anchor: .bottom)
                        .animation(shown && animated ? .spring(duration: 0.6, bounce: 0.35).delay(0.4 + Double(month) * 0.045) : nil,
                                   value: shown)
                    Text(symbols.indices.contains(month) ? symbols[month] : "")
                        .font(.caption2.weight(.semibold))
                        .foregroundStyle(busiest ? WrappedPalette.accent : .white.opacity(0.8))
                }
                .frame(maxWidth: .infinity)
            }
        }
        .frame(height: 180)
        .padding(.top, 8)
        .accessibilityHidden(true)
    }
}

private struct WrappedRowView: View {
    let row: WrappedRow
    let rank: Int
    let slideId: String
    let posters: Bool

    var body: some View {
        HStack(spacing: 14) {
            lead.frame(width: 40)
            VStack(alignment: .leading, spacing: 2) {
                Text(row.title).font(.headline).lineLimit(2)
                Text(row.detail).font(.subheadline).foregroundStyle(.white.opacity(0.82)).lineLimit(2)
            }
            Spacer(minLength: 0)
        }
    }

    @ViewBuilder private var lead: some View {
        if posters, let movie = row.movie, ["moments", "chatter"].contains(slideId) {
            MovieArtwork(movie: movie).frame(width: 40, height: 60).clipShape(.rect(cornerRadius: 8))
        } else if ["topRated", "mostWatched", "members", "genres"].contains(slideId) {
            Text("\(rank)").font(.headline)
                .foregroundStyle(rank == 1 ? Color.black : Color.white)
                .frame(width: 36, height: 36)
                .background(rank == 1 ? WrappedPalette.accent : Color.white.opacity(0.18), in: .circle)
        } else {
            Text(slideId == "places" ? (row.detail.hasSuffix("at home") ? "🛋️" : "🎟️") : slideId == "feelings" ? "✦" : "•")
                .font(.title3).foregroundStyle(WrappedPalette.accent)
        }
    }
}

/// Emoji that tumble down the card once when it opens.
private struct WrappedConfetti: View {
    private struct Piece {
        let glyph: String
        let x: CGFloat
        let size: CGFloat
        let delay: Double
        let duration: Double
        let spin: Double
        let drift: CGFloat
    }

    @State private var falling = false
    @State private var pieces: [Piece] = (0..<24).map { _ in
        Piece(glyph: ["🎬", "🍿", "⭐", "🎟️", "✨", "🎉"].randomElement()!, x: .random(in: 0.04...0.96),
              size: .random(in: 18...34), delay: .random(in: 0...0.5), duration: .random(in: 1.8...3.2),
              spin: .random(in: -300...300), drift: .random(in: -60...60))
    }

    var body: some View {
        GeometryReader { proxy in
            ForEach(pieces.indices, id: \.self) { index in
                let piece = pieces[index]
                Text(piece.glyph).font(.system(size: piece.size))
                    .rotationEffect(.degrees(falling ? piece.spin : 0))
                    .position(x: piece.x * proxy.size.width + (falling ? piece.drift : 0),
                              y: falling ? proxy.size.height + 60 : -40)
                    .animation(.easeIn(duration: piece.duration).delay(piece.delay), value: falling)
            }
        }
        .allowsHitTesting(false)
        .accessibilityHidden(true)
        .task {
            try? await Task.sleep(for: .milliseconds(80))
            falling = true
        }
    }
}

/// The current card rendered as a PNG for the share sheet.
struct WrappedShareImage: Transferable, Sendable {
    let slide: WrappedSlide
    let index: Int
    let title: String

    static var transferRepresentation: some TransferRepresentation {
        DataRepresentation(exportedContentType: .png) { card in try await card.png() }
    }

    @MainActor private func png() throws -> Data {
        let renderer = ImageRenderer(content: WrappedShareCard(slide: slide, index: index, title: title))
        renderer.scale = 3
        guard let data = renderer.uiImage?.pngData() else { throw CocoaError(.fileWriteUnknown) }
        return data
    }
}

private struct WrappedShareCard: View {
    let slide: WrappedSlide
    let index: Int
    let title: String

    var body: some View {
        ZStack(alignment: .bottom) {
            WrappedBackdrop(index: index, animated: false)
            WrappedCard(slide: slide, isCurrent: true, live: false)
            Text("TheaterLog · \(title)").font(.caption.weight(.semibold)).foregroundStyle(.white.opacity(0.7)).padding(.bottom, 20)
        }
        .foregroundStyle(.white)
        .frame(width: 390, height: 693)
        .environment(\.colorScheme, .dark)
    }
}
