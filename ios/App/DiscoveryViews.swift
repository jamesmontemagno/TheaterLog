import SwiftUI
import TheaterLogCore

struct FeedView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @Environment(\.scenePhase) private var scenePhase
    @Binding var showSettings: Bool
    let isSelected: Bool
    @State private var path = NavigationPath()
    @State private var setup = false
    @State private var managing = false
    @State private var pushIntro: PushIntroMode?
    @State private var section = "Watched"
    @State private var showWrapped = false
    @State private var dismissedWrappedYear: Int?
    private var wrappedYear: Int { WrappedPresentation.defaultYear(.now) }
    private var wrappedDismissalKey: String? {
        guard let group = model.group else { return nil }
        let identity = model.identityId ?? (model.isDemo ? "demo" : "anonymous")
        return "theaterlog.wrapped.dismissed.circle.\(identity).\(group.membershipId).\(wrappedYear)"
    }

    private var pushIntroMembership: String? {
        guard isSelected, scenePhase == .active, path.isEmpty, !showSettings, !managing, !setup,
              model.startupComplete, model.pendingPushMembership == nil,
              model.recoveryCode == nil, model.errorMessage == nil, model.canUsePush,
              model.isAuthenticated, model.isOnline, !model.hasSeenPushIntro else { return nil }
        return model.group?.membershipId
    }

    var body: some View {
        NavigationStack(path: $path) {
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 20) {
                    if let group = model.group {
                        VStack(alignment: .leading, spacing: 8) {
                            circleMenu
                            Text("\(group.members.count) \(group.members.count == 1 ? "person" : "people") · a shared love of the big screen").foregroundStyle(.secondary)
                            if model.isRefreshingCircle {
                                LoadingStatus("Refreshing visits…", systemImage: "arrow.triangle.2.circlepath")
                                    .accessibilityIdentifier("refreshingCircle")
                            }
                        }.padding(.vertical)
                        if WrappedPresentation.inSeason(.now) && dismissedWrappedYear != wrappedYear {
                            wrappedBanner(model.directory.name(for: group))
                        }
                        Picker("Circle content", selection: $section) {
                            Text("Watched").tag("Watched")
                            Text("Wishlist").tag("Wishlist")
                        }
                        .pickerStyle(.segmented)
                        .accessibilityIdentifier("circleSection")
                        if section == "Wishlist" {
                            CircleWishlistView()
                        } else {
                            if !model.isOnline {
                                Label(model.feed.isEmpty ? "Offline · no saved visits for this circle" : "Offline · showing saved visits",
                                      systemImage: "wifi.slash").foregroundStyle(.secondary)
                            } else if let error = model.feedError {
                                Label(error, systemImage: "exclamationmark.triangle")
                                Button("Retry") { Task { await model.retryFeed() } }.frame(minHeight: 44)
                            } else if model.feed.isEmpty && (model.isFeedLoading || model.isSyncing) {
                                LoadingStatus("Loading visits…", systemImage: "ticket")
                            } else if model.feed.isEmpty {
                                ContentUnavailableView("The first ticket is yours", systemImage: "ticket",
                                    description: Text("Search for a film and log a visit. Shared visits from your circle appear here."))
                            }
                            ForEach(model.feed) { item in
                                CircleFeedCard(item: item, audience: model.circleEpoch) {
                                    FeedCard(item: item, allowsReviewExpansion: true, framed: false) { path.append(item.movie) }
                                }
                            }
                            if model.feedCursor != nil {
                                Button { Task { await model.loadMoreFeed() } } label: {
                                    if model.isLoadingEarlierVisits {
                                        HStack(spacing: 10) {
                                            ProgressView().tint(theme.accent)
                                            Text("Loading earlier visits…")
                                        }
                                    } else {
                                        Text("Load earlier visits")
                                    }
                                }
                                .buttonStyle(.glass).frame(maxWidth: .infinity)
                                .disabled(model.isFeedLoading || !model.isOnline)
                                .accessibilityIdentifier("loadEarlierVisits")
                            }
                        }
                    } else if !model.groups.isEmpty {
                        circleMenu
                        Text("Choose who to share with on this device. Until then, new visits stay private.")
                            .foregroundStyle(.secondary)
                    } else if model.isSyncing {
                        LoadingStatus("Loading circles…", systemImage: "person.3")
                    } else {
                        VStack(alignment: .leading, spacing: 18) {
                            Image(systemName: "person.3.sequence.fill").font(.system(size: 56)).foregroundStyle(theme.accent)
                            Text("A little circle.\nA lot of cinema.").font(.system(.largeTitle, design: theme.isRetro ? .rounded : .serif).bold())
                            Text("Create a private group with your friends or join with an invite code. Your log works on its own, too.")
                                .foregroundStyle(.secondary)
                            Button("Create or join a circle") { setup = true }.theaterPrimaryButton(theme: theme)
                                .disabled(!model.isAuthenticated)
                        }.padding(.vertical, 48)
                    }
                    TMDBAttribution()
                }.padding(20)
            }
            .id(model.circleEpoch)
            .theaterBackground().navigationTitle("Your circle").navigationBarTitleDisplayMode(.inline)
            .refreshable {
                if section == "Wishlist" { await model.syncWishlist() }
                else if model.group != nil { await model.retryFeed() }
                else { await model.sync() }
            }
            .onDisappear { model.endFeedBrowsing() }
            .task(id: section) {
                if section == "Wishlist" {
                    model.endFeedBrowsing()
                    await model.syncWishlist()
                }
            }
            .task(id: wrappedDismissalKey) { refreshWrappedDismissal() }
            .onChange(of: scenePhase) { _, phase in
                if phase == .active { refreshWrappedDismissal() }
            }
            .navigationDestination(for: Movie.self) { MovieDetailView(movie: $0) }
            .navigationDestination(isPresented: $showSettings) { SettingsView() }
            .navigationDestination(isPresented: $managing) { ManageCirclesView() }
            .onChange(of: model.openCircleRequest) {
                showSettings = false; managing = false; path = NavigationPath()
            }
            .toolbar {
                ToolbarItem(placement: .topBarLeading) {
                    Button { showSettings = true } label: {
                        Label("Settings", systemImage: "gearshape")
                    }
                    .foregroundStyle(theme.accent)
                    .accessibilityIdentifier("openSettings")
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button("Refresh", systemImage: "arrow.clockwise") {
                        Task {
                            if section == "Wishlist" { await model.syncWishlist() }
                            else { await model.sync(refreshWatched: true) }
                        }
                    }
                    .foregroundStyle(theme.accent)
                    .disabled(model.isSyncing || model.isWishlistSyncing)
                }
            }
            .sheet(isPresented: $setup) { GroupSetupView() }
            .sheet(item: $pushIntro) { mode in CircleNotificationIntro(mode: mode) }
            .fullScreenCover(isPresented: $showWrapped) { WrappedView(kind: .circle) }
            .task(id: pushIntroMembership) {
                guard let membership = pushIntroMembership else { return }
                let mode = await model.pushIntroMode()
                if !Task.isCancelled, pushIntroMembership == membership { pushIntro = mode }
            }
        }
    }

    private func wrappedBanner(_ name: String) -> some View {
        HStack(spacing: 4) {
            Button { showWrapped = true } label: {
            HStack(spacing: 12) {
                Image(systemName: "sparkles").font(.title2).foregroundStyle(theme.accent)
                VStack(alignment: .leading, spacing: 2) {
                    Text("\(String(wrappedYear)) Wrapped is here").font(.headline)
                    Text("Relive \(name)'s year at the movies").font(.subheadline).foregroundStyle(theme.secondary)
                }
                Spacer(minLength: 0)
                Image(systemName: "chevron.right").foregroundStyle(theme.secondary)
            }
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityHint("Opens your circle's year in review")
            .accessibilityIdentifier("openCircleWrapped")
            Button { dismissWrappedBanner() } label: {
                Image(systemName: "xmark").font(.caption.weight(.semibold))
                    .frame(width: 44, height: 44)
            }
            .accessibilityLabel("Dismiss \(wrappedYear) Wrapped banner")
            .accessibilityIdentifier("dismissCircleWrapped")
        }
        .padding(.leading, 14)
        .padding(.trailing, 4)
        .background(theme.surface, in: .rect(cornerRadius: theme.radius(18)))
    }

    private func refreshWrappedDismissal() {
        guard let key = wrappedDismissalKey else {
            dismissedWrappedYear = nil
            return
        }
        dismissedWrappedYear = UserDefaults.standard.bool(forKey: key) ? wrappedYear : nil
    }

    private func dismissWrappedBanner() {
        guard let key = wrappedDismissalKey else { return }
        UserDefaults.standard.set(true, forKey: key)
        dismissedWrappedYear = wrappedYear
    }

    private var circleMenu: some View {
        let title = model.group.map(model.directory.name) ?? "Choose a circle"
        return Menu {
            if let active = model.group {
                Picker("Active circle", selection: Binding<CircleKey>(
                    get: { active.key },
                    set: { key in
                        if let target = model.groups.first(where: { $0.key == key }) { model.selectCircle(target) }
                    })) {
                    ForEach(model.groups) { circle in
                        Text(model.directory.name(for: circle)).tag(circle.key)
                            .accessibilityIdentifier("selectCircle-\(circle.id)")
                    }
                }.pickerStyle(.inline)
            } else {
                ForEach(model.groups) { circle in
                    Button(model.directory.name(for: circle)) { model.selectCircle(circle) }
                        .accessibilityIdentifier("selectCircle-\(circle.id)")
                }
            }
            Divider()
            if model.group != nil {
                Button("Year in Review", systemImage: "sparkles") { showWrapped = true }
                    .accessibilityIdentifier("circleYearInReview")
            }
            Button("Manage Circles", systemImage: "person.3") { managing = true }
                .accessibilityIdentifier("manageCirclesShortcut")
        } label: {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Text(title).font(.system(.largeTitle, design: theme.isRetro ? .rounded : .serif).bold())
                    .multilineTextAlignment(.leading).fixedSize(horizontal: false, vertical: true)
                Image(systemName: "chevron.down").font(.headline).foregroundStyle(theme.accent)
            }
            .foregroundStyle(.primary).frame(minHeight: 44)
        }
        .disabled(model.isBusy)
        .accessibilityLabel("Active circle")
        .accessibilityValue(title)
        .accessibilityIdentifier("circleSwitcher")
    }
}

struct CircleWishlistView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize
    @Environment(\.appTheme) private var theme
    @State private var crewRefresh = UUID()
    private var items: [WishlistItem] { model.sharedWishlist?.items ?? [] }
    private var pendingMovies: [Int] {
        var seen = Set(items.map(\.id))
        return (model.sharedWishlist?.outbox ?? []).compactMap {
            seen.insert($0.movieId).inserted ? $0.movieId : nil
        }
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 20) {
            Text("Shared one film at a time. Your personal wishlist stays private.")
                .font(.subheadline).foregroundStyle(.secondary)
            if !model.isOnline || (model.wishlistError != nil && model.sharedWishlist?.fetchedAt != nil) {
                Label(model.isOnline ? "Cached wishlist · couldn't refresh" :
                        (model.sharedWishlist?.fetchedAt == nil ? "Offline · wishlist not loaded" : "Cached wishlist · offline"),
                      systemImage: model.isOnline ? "clock.arrow.circlepath" : "wifi.slash")
                    .accessibilityIdentifier("wishlistCachedOffline")
            }
            if model.isWishlistSyncing {
                LoadingStatus("Updating shared wishlist…", systemImage: "gift")
                    .accessibilityIdentifier("wishlistLoading")
            }
            if let error = model.wishlistError {
                Text(error).font(.subheadline).accessibilityIdentifier("wishlistError")
                Button("Retry loading wishlist") { Task { await model.syncWishlist() } }
                    .frame(minHeight: 44).accessibilityIdentifier("retryCircleWishlist")
            }
            if items.isEmpty && !model.isWishlistSyncing && model.sharedWishlist?.fetchedAt != nil {
                Label("Nothing shared yet. Your wishlist stays private until you share a movie.", systemImage: "gift")
                    .font(.title3).accessibilityIdentifier("circleWishlistEmpty")
            } else if items.isEmpty && !model.isWishlistSyncing && model.wishlistError == nil {
                Text(model.isOnline ? "Refresh to see your circle's wishlist." : "No cached wishlist. Connect to load your circle.")
                    .foregroundStyle(.secondary)
            }
            ForEach(items) { item in
                VStack(alignment: .leading, spacing: 12) {
                    NavigationLink(value: item.movie) {
                        let layout = dynamicTypeSize.isAccessibilitySize ?
                            AnyLayout(VStackLayout(alignment: .leading, spacing: 14)) :
                            AnyLayout(HStackLayout(alignment: .top, spacing: 14))
                        layout {
                            MovieArtwork(movie: item.movie)
                                .frame(width: dynamicTypeSize.isAccessibilitySize ? 120 : 82,
                                       height: dynamicTypeSize.isAccessibilitySize ? 180 : 123)
                                .clipShape(.rect(cornerRadius: theme.radius(12))).accessibilityHidden(true)
                            VStack(alignment: .leading, spacing: 8) {
                                Text(item.movie.title).font(.system(.title3, design: .serif).bold())
                                Text(item.movie.year).foregroundStyle(.secondary)
                                Text("Shared by \(item.members.map(\.displayName).joined(separator: ", "))")
                                    .font(.subheadline).foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                                WishlistCrewStatus(movie: item.movie, refresh: crewRefresh, includeCurrentUser: true)
                            }
                            .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }
                    .buttonStyle(.plain)
                    .accessibilityIdentifier("circle-wishlist-movie-\(item.id)")
                    WishlistPendingView(movieId: item.id)
                }
                .padding(16)
                .background(theme.surface, in: .rect(cornerRadius: theme.radius(18)))
                .overlay {
                    if theme.isRetro { Rectangle().strokeBorder(theme.border, lineWidth: 2) }
                }
            }
            ForEach(pendingMovies, id: \.self) { movieId in
                VStack(alignment: .leading, spacing: 8) {
                    Text(model.wishlist.first(where: { $0.id == movieId })?.title ??
                         model.movies[movieId]?.title ?? "Movie #\(movieId)").font(.headline)
                    WishlistPendingView(movieId: movieId)
                }
                .padding(16).frame(maxWidth: .infinity, alignment: .leading)
                .background(theme.surface, in: .rect(cornerRadius: theme.radius(18)))
                .overlay {
                    if theme.isRetro { Rectangle().strokeBorder(theme.border, lineWidth: 2) }
                }
            }
            if model.sharedWishlist?.nextCursor != nil {
                Button("Load more wishlist movies") { Task { await model.syncWishlist(loadMore: true) } }
                    .buttonStyle(.glass).frame(minHeight: 44)
                    .disabled(model.isWishlistSyncing || !model.isOnline)
                    .accessibilityIdentifier("loadMoreWishlist")
            }
        }
        .onAppear { crewRefresh = UUID() }
    }
}

struct WishlistPendingView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    let movieId: Int
    var share: AppModel.CircleWishlistShare?
    var body: some View {
        let intent = share == nil ? model.sharedWishlist?.intent(for: movieId) : share?.pending
        let next = share == nil ? model.sharedWishlist?.outbox.last { $0.movieId == movieId } : share?.next
        let scope = share?.scope ?? model.wishlistScope
        let identifier = share.map { "\($0.group.id)-\(movieId)" } ?? String(movieId)
        if let intent, let scope {
            VStack(alignment: .leading, spacing: 8) {
                Label(intent.label, systemImage: intent.status == .queued ? "clock" : "exclamationmark.triangle")
                    .foregroundStyle(theme.accent)
                    .accessibilityIdentifier("wishlistStatus-\(identifier)")
                if let next, next.id != intent.id {
                    Text("\(next.label) next").font(.footnote)
                }
                if let error = intent.error { Text(error).font(.footnote).foregroundStyle(.secondary) }
                if intent.status != .queued {
                    Button(intent.status == .conflict ? "Retry my choice" : "Retry") {
                        Task { await model.retryWishlistShare(movieId, scope: scope, intentId: intent.id) }
                    }
                    .frame(minHeight: 44).disabled(model.isWishlistSyncing || model.isBusy)
                    .accessibilityHint(share.map { Text("Retry sharing changes for \(model.directory.name(for: $0.group))") } ?? Text(""))
                    .accessibilityIdentifier("retryWishlist-\(identifier)")
                }
            }
        }
    }
}

struct WishlistSharingView: View {
    @Environment(AppModel.self) private var model
    let movie: Movie
    var body: some View {
        if model.groups.isEmpty {
            Label("Your personal wishlist is private. Join a circle to share a movie.", systemImage: "lock")
                .font(.subheadline).foregroundStyle(.secondary)
        } else {
            let shares = model.wishlistShares(for: movie.id)
            VStack(alignment: .leading, spacing: 12) {
                Label("Wishlist sharing", systemImage: "gift").font(.title2.bold())
                Text("Saving a movie to your personal wishlist never shares it. Pick the circles that can see it.")
                    .font(.subheadline).foregroundStyle(.secondary)
                ForEach(shares) { share in
                    let name = model.directory.name(for: share.group)
                    VStack(alignment: .leading, spacing: 2) {
                        Toggle(name, isOn: Binding(
                            get: { share.desired },
                            set: { wanted in Task { await model.setWishlistShare(movie, shared: wanted, in: share) } }
                        ))
                        .frame(minHeight: 44)
                        .disabled(model.isBusy || !model.isAuthenticated)
                        .accessibilityIdentifier("toggleCircleWishlist-\(share.group.id)")
                        if share.pending == nil {
                            Text(status(share, name: name)).font(.caption).foregroundStyle(.secondary)
                                .accessibilityIdentifier("wishlistShareState-\(share.group.id)")
                        } else {
                            WishlistPendingView(movieId: movie.id, share: share)
                        }
                    }
                }
                Text("Removal takes effect after confirmation. Other devices may keep downloaded copies until they reconnect.")
                    .font(.footnote).foregroundStyle(.secondary)
            }
            .task(id: model.circleEpoch) { await model.loadWishlistStates(movie.id) }
        }
    }

    private func status(_ share: AppModel.CircleWishlistShare, name: String) -> String {
        guard let state = share.state else {
            return model.isOnline ? "Share status not checked yet" : "Share status unavailable offline"
        }
        return (state.shared ? "Shared with \(name)" : "Not shared with \(name)") + (model.isOnline ? "" : " · last confirmed offline")
    }
}

private struct WishlistShareOffer: Identifiable {
    let id = UUID()
    let movie: Movie
    let audience: AppModel.WishlistAudience
}

/// Offered after saving a movie to the wishlist: pick which circles can see it.
struct WishlistCirclesSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let movie: Movie
    let audience: AppModel.WishlistAudience
    private var circles: [TheaterLogCore.Group] { audience.circles }
    @State private var selected: Set<String>
    init(movie: Movie, audience: AppModel.WishlistAudience) {
        self.movie = movie; self.audience = audience
        _selected = State(initialValue: Set([audience.preselected?.id].compactMap { $0 }))
    }
    private var stale: Bool {
        !model.isCurrentWishlistAudience(audience)
    }
    private var shareTitle: String {
        let chosen = circles.filter { selected.contains($0.id) }
        if chosen.count == 1, let only = chosen.first { return "Share with \(audience.directory.name(for: only))" }
        return chosen.count == circles.count ? "Share with all circles" : "Share with \(chosen.count) circles"
    }
    var body: some View {
        NavigationStack {
            Form {
                Section {
                    ForEach(circles) { circle in
                        Toggle(audience.directory.name(for: circle), isOn: Binding(
                            get: { selected.contains(circle.id) },
                            set: { if $0 { selected.insert(circle.id) } else { selected.remove(circle.id) } }
                        ))
                        .accessibilityIdentifier("wishlistCircle-\(circle.id)")
                    }
                } footer: {
                    Text(stale ? "Your circles changed. Close and try again."
                         : "\(movie.title) is saved to your private wishlist. Choose which circles can see it too.")
                }
                Section {
                    Button(shareTitle) {
                        let choices = selected
                        Task { await model.setWishlistShare(movie, selected: choices, audience: audience) }
                        dismiss()
                    }
                    .disabled(selected.isEmpty || stale)
                    .accessibilityIdentifier("shareNewWishlistMovie")
                    Button("Keep private", role: .cancel) { dismiss() }
                        .accessibilityIdentifier("keepNewWishlistMoviePrivate")
                }
            }
            .navigationTitle("Share with your circles?").navigationBarTitleDisplayMode(.inline)
        }
        .presentationDetents([.medium, .large])
    }
}

struct SearchView: View {
    private enum BrowseSection: String, CaseIterable {
        case upcoming = "Upcoming"
        case recent = "Searches"
        case matches = "Circle Matches"
    }
    private struct SearchRequest: Hashable {
        let query: String
        let section: BrowseSection
        let identityId: String?
        let group: UUID
    }
    @Environment(AppModel.self) private var model
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize
    @Environment(\.appTheme) private var theme
    var loggingMode = false
    var embeddedInNavigationStack = false
    @State private var query = ""
    @State private var section: BrowseSection = .upcoming
    @State private var results: [Movie] = []
    @State private var loading = false
    @State private var more = false
    @State private var page = 1
    @State private var message: String?
    @State private var showingSavedUpcomingFallback = false
    @State private var crewRefresh = UUID()
    @State private var loadedRequest: SearchRequest?
    @State private var matches: [CircleMatch] = []
    @State private var matchCursor: String?
    @State private var matchesLoaded = false
    @State private var matchError: String?
    @State private var matchGeneration = 0
    private var columns: [GridItem] {
        dynamicTypeSize.isAccessibilitySize ? [GridItem(.flexible())] : [GridItem(.adaptive(minimum: 140), spacing: 18)]
    }
    private var matchesAvailable: Bool { model.group != nil && model.isAuthenticated }
    private var sections: [BrowseSection] { matchesAvailable ? BrowseSection.allCases : [.upcoming, .recent] }
    private var showingMatches: Bool { !loggingMode && query.trimmed.isEmpty && section == .matches }
    private var currentRequest: SearchRequest {
        SearchRequest(query: query, section: section, identityId: model.identityId, group: model.circleEpoch)
    }
    private var visibleMatches: [CircleMatch] {
        loadedRequest == currentRequest ? CircleMatches.unlogged(matches, entries: model.entries) : []
    }
    private var displayedMovies: [Movie] {
        if query.trimmed.isEmpty {
            if loggingMode { return model.wishlist }
            if section == .recent { return model.cachedRecentSearchMovies() }
            if section == .matches { return visibleMatches.map(\.movie) }
        }
        return results
    }
    private var showsMore: Bool {
        if showingMatches { return matchCursor != nil && matchesLoaded }
        return more && (!query.trimmed.isEmpty || section == .upcoming)
    }
    private func upcomingMovies(_ movies: [Movie]) -> [Movie] {
        model.isDemo ? movies : MovieReleaseDate.filterCurrentAndUpcoming(movies)
    }
    private var sectionHeading: String {
        if loggingMode { return "ON YOUR RADAR" }
        if section == .recent { return "RECENT SEARCH RESULTS" }
        if section == .matches { return "RATED 4+ BY YOUR CIRCLE" }
        if model.isDemo { return "SAMPLE FILMS" }
        return showingSavedUpcomingFallback ? "SAVED FILMS" : "UPCOMING IN THEATERS"
    }
    @ViewBuilder var body: some View {
        if embeddedInNavigationStack {
            searchContent
        } else {
            NavigationStack {
                searchContent
                    .navigationDestination(for: Movie.self) { MovieDetailView(movie: $0) }
            }
        }
    }

    private var searchContent: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 18) {
                    if query.trimmed.isEmpty {
                        Text(loggingMode ? "What did you see?" : "Find your next\nbig-screen memory.")
                            .font(.system(.largeTitle, design: theme.isRetro ? .rounded : .serif).bold()).padding(.vertical, 20)
                        if loggingMode {
                            Text("Choose a saved film or search for a title. Every log creates a separate cinema visit.")
                                .foregroundStyle(.secondary)
                        } else {
                            Picker("Browse movies", selection: $section) {
                                ForEach(sections, id: \.self) { item in
                                    Text(item.rawValue).tag(item)
                                }
                            }
                            .pickerStyle(.segmented)
                            .accessibilityIdentifier("discoverSection")
                        }
                        TheaterOverline(text: sectionHeading)
                    }
                    if let message, !query.trimmed.isEmpty || section != .recent {
                        Label(message, systemImage: "info.circle").font(.footnote).foregroundStyle(.secondary)
                    }
                    if loading && displayedMovies.isEmpty {
                        LoadingStatus("Finding films…", systemImage: "magnifyingglass")
                            .frame(maxWidth: .infinity)
                    }
                    if loggingMode && query.trimmed.isEmpty && displayedMovies.isEmpty {
                        ContentUnavailableView("Nothing on your radar yet", systemImage: "gift",
                            description: Text("Search above to find a movie and log a visit. To save one for later, open its details and tap Wishlist."))
                    }
                    LazyVGrid(columns: columns, alignment: .leading, spacing: 24) {
                        ForEach(displayedMovies) { movie in
                            NavigationLink(value: movie) {
                                VStack(alignment: .leading, spacing: 8) {
                                    PosterCard(movie: movie)
                                    if loggingMode && query.trimmed.isEmpty {
                                        WishlistCrewStatus(movie: movie, refresh: crewRefresh)
                                    }
                                    if showingMatches, let match = matches.first(where: { $0.id == movie.id }) {
                                        Label(CircleMatches.attribution(match), systemImage: "star.fill")
                                            .font(.caption).foregroundStyle(theme.accent)
                                            .fixedSize(horizontal: false, vertical: true)
                                            .accessibilityLabel(CircleMatches.accessibilityLabel(match))
                                            .accessibilityIdentifier("circle-match-\(movie.id)")
                                    }
                                }
                            }
                                .buttonStyle(.plain)
                                .accessibilityElement(children: .combine)
                                .accessibilityIdentifier("\(loggingMode ? "log-movie" : "movie")-\(movie.id)")
                        }
                    }
                    if !loading && !query.trimmed.isEmpty && results.isEmpty && message == nil {
                        ContentUnavailableView.search(text: query)
                    }
                    if !loggingMode && query.trimmed.isEmpty && section == .recent && displayedMovies.isEmpty {
                        ContentUnavailableView("No recent searches", systemImage: "clock",
                            description: Text("Search for a film to see it here later."))
                    }
                    if showingMatches && !loading && displayedMovies.isEmpty {
                        if let matchError {
                            ContentUnavailableView {
                                Label("Couldn't load circle matches", systemImage: "exclamationmark.triangle")
                            } description: {
                                Text(matchError)
                            } actions: {
                                Button("Try Again") { Task { await search() } }.buttonStyle(.glass)
                            }
                        } else if matchesLoaded {
                            ContentUnavailableView("No circle matches yet", systemImage: "person.2",
                                description: Text("Films someone in your circle rates 4 stars or higher show up here until you log them yourself."))
                        }
                    }
                    if showsMore {
                        Button(loading ? "Loading…" : "More films") { Task { await loadMore() } }
                            .buttonStyle(.glass).disabled(loading).frame(maxWidth: .infinity)
                    }
                    TMDBAttribution()
            }.padding(20)
        }
        .theaterBackground()
        .navigationTitle(loggingMode ? "Log a movie viewing" : "Discover")
        .searchable(text: $query,
                    placement: loggingMode ? .navigationBarDrawer(displayMode: .always) : .automatic,
                    prompt: "Search movies")
        .task(id: currentRequest) {
            // Returning from a detail view restarts this task; keep loaded results and scroll position.
            if loadedRequest == currentRequest { return }
            await search()
        }
        .onChange(of: matchesAvailable) {
            // Leaving the circle removes the segment; typed search is kept.
            if !matchesAvailable && section == .matches { section = .upcoming }
        }
        .refreshable {
            if loggingMode && query.trimmed.isEmpty {
                await model.sync()
                crewRefresh = UUID()
            } else { await search() }
        }
    }
    private func search() async {
        let term = query.trimmed
        let request = currentRequest
        loadedRequest = nil
        more = false; page = 1; message = nil; showingSavedUpcomingFallback = false
        if term.isEmpty && !loggingMode && section == .matches {
            await loadMatches(reset: true)
            return
        }
        results = term.isEmpty && !loggingMode ? [] : model.cachedSearch(term)
        if term.isEmpty && (loggingMode || section == .recent) { loading = false; loadedRequest = request; return }
        loading = true
        do {
            if !term.isEmpty { try await Task.sleep(for: .milliseconds(350)) }
            let response: SearchPage
            if term.isEmpty { response = try await model.upcoming() }
            else { response = try await model.search(term) }
            try Task.checkCancellation()
            guard query.trimmed == term else { return }
            results = term.isEmpty ? upcomingMovies(response.items) : response.items
            more = response.hasMore; page = response.page
            loading = false
            loadedRequest = request
        } catch {
            guard !Task.isCancelled, query.trimmed == term else { return }
            loading = false
            loadedRequest = request
            if term.isEmpty {
                results = upcomingMovies(model.cachedSearch(""))
                showingSavedUpcomingFallback = true
            }
            message = results.isEmpty ? error.localizedDescription :
                "\(term.isEmpty ? "Showing saved films" : "Showing saved matches"). \(error.localizedDescription)"
            if let error = error as? APIError, error.status == 401 || error.status == 403 { await model.handle(error) }
        }
    }
    /// Loads the first (or, with `reset: false`, the next) Circle Matches page for the current identity and circle access.
    private func loadMatches(reset: Bool) async {
        let request = currentRequest
        // A reset starts a new generation; results and errors from earlier loads (such as an in-flight
        // "More films" page) are discarded so they can't splice an old page or cursor into the fresh list.
        if reset { matchGeneration += 1; matches = []; matchCursor = nil; matchesLoaded = false }
        let generation = matchGeneration
        matchError = nil; message = nil
        loading = true
        do {
            let response = try await model.circleMatches(cursor: reset ? nil : matchCursor)
            try Task.checkCancellation()
            guard generation == matchGeneration, request == currentRequest else { return }
            matches = CircleMatches.merging(matches, response?.items ?? [])
            matchCursor = response?.nextCursor
            matchesLoaded = true
            loading = false
            loadedRequest = request
        } catch {
            guard !Task.isCancelled, !(error is CancellationError), generation == matchGeneration,
                  request == currentRequest else { return }
            loading = false
            loadedRequest = request
            // Keep matches already shown; only an empty list switches to the retry state.
            if matches.isEmpty { matchError = error.localizedDescription }
            else { message = "Couldn't load more matches. \(error.localizedDescription)" }
        }
    }
    private func loadMore() async {
        if showingMatches { await loadMatches(reset: false); return }
        let term = query.trimmed
        loading = true
        do {
            let response: SearchPage
            if term.isEmpty { response = try await model.upcoming(page: page + 1) }
            else { response = try await model.search(term, page: page + 1) }
            guard query.trimmed == term else { return }
            let ids = Set(results.map(\.id))
            let newItems = term.isEmpty ? upcomingMovies(response.items) : response.items
            results += newItems.filter { !ids.contains($0.id) }
            page = response.page; more = response.hasMore
        } catch {
            guard query.trimmed == term else { return }
            message = error.localizedDescription
        }
        loading = false
    }
}

private struct WishlistCrewStatus: View {
    private struct Request: Hashable {
        let movieId: Int
        let identityId: String?
        let group: UUID
        let isOnline: Bool
        let isAuthenticated: Bool
        let isBusy: Bool
        let isSyncing: Bool
        let isWishlistSyncing: Bool
        let includeCurrentUser: Bool
        let demoRevision: Int
        let refresh: UUID
    }

    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    let movie: Movie
    let refresh: UUID
    var includeCurrentUser = false
    @State private var summary: CrewViewingSummary?
    @State private var loading = false
    @State private var error: String?

    private var request: Request {
        Request(movieId: movie.id, identityId: model.identityId, group: model.circleEpoch,
                isOnline: model.isOnline, isAuthenticated: model.isAuthenticated, isBusy: model.isBusy,
                isSyncing: model.isSyncing, isWishlistSyncing: model.isWishlistSyncing,
                includeCurrentUser: includeCurrentUser, demoRevision: model.isDemo ? model.revision : 0,
                refresh: refresh)
    }
    private var currentSummary: CrewViewingSummary? {
        summary?.isCurrent(identityId: model.identityId, group: model.group) == true ? summary : nil
    }
    private var isCached: Bool {
        !model.isOnline || loading || model.isSyncing || model.isWishlistSyncing || model.isBusy || error != nil
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            if model.group != nil {
                if model.isAuthenticated {
                    if let summary = currentSummary, let label = summary.label {
                        Label(isCached ? "Cached · \(label)" : label, systemImage: "person.2.fill")
                            .foregroundStyle(theme.accent)
                            .accessibilityLabel("\(isCached ? "Cached. " : "")\(summary.accessibilityLabel ?? label)")
                            .accessibilityIdentifier("crew-viewed-\(movie.id)")
                    } else if includeCurrentUser, currentSummary != nil, !isCached {
                        Text("No crew members have seen this yet")
                            .accessibilityIdentifier("crew-viewed-\(movie.id)")
                    }
                    if !model.isOnline && currentSummary?.label == nil {
                        Label("Crew viewing status unavailable offline", systemImage: "wifi.slash")
                    } else if let error {
                        Label("Couldn't refresh crew viewings. \(error) Pull to retry.", systemImage: "exclamationmark.triangle")
                    } else if (loading || model.isSyncing || model.isWishlistSyncing || model.isBusy) &&
                                currentSummary?.label == nil {
                        Label("Checking crew viewings…", systemImage: "clock")
                    }
                } else {
                    Label("Recover your identity to check crew viewings", systemImage: "lock")
                }
            }
        }
        .font(.caption).foregroundStyle(.secondary)
        .fixedSize(horizontal: false, vertical: true)
        .task(id: request) { await load() }
    }

    private func load() async {
        let key = request
        error = nil
        guard model.isAuthenticated, model.group != nil, model.isOnline,
              !model.isBusy, !model.isSyncing, !model.isWishlistSyncing else { loading = false; return }
        loading = true
        defer { if key == request { loading = false } }
        do {
            let stats = try await model.stats(for: movie)
            guard !Task.isCancelled, key == request, let identityId = model.identityId,
                  let group = model.group else { return }
            summary = stats.map {
                CrewViewingSummary(stats: $0, identityId: identityId, group: group,
                                   includeCurrentUser: includeCurrentUser)
            }
        } catch {
            guard !Task.isCancelled, key == request else { return }
            self.error = error.localizedDescription
        }
    }
}

struct MovieDetailView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    let movie: Movie
    @State private var fullMovie: Movie?
    @State private var stats: MovieStats?
    @State private var statsSignature: UUID?
    @State private var statsError: String?
    @State private var log = false
    @State private var offerShare: WishlistShareOffer?
    private static let releaseDateParsingStyle = Date.ISO8601FormatStyle().year().month().day()
    // Release dates are calendar dates; UTC prevents local time zones from shifting the day.
    private static let releaseDateDisplayStyle = Date.FormatStyle(
        date: .long, time: .omitted, timeZone: TimeZone(secondsFromGMT: 0)!)
    private var displayed: Movie { fullMovie ?? movie }
    private var isWishlisted: Bool { model.wishlist.contains { $0.id == movie.id } }
    private var isFavorite: Bool { model.favorites.contains(movie.id) }
    private var groupSignature: UUID { model.circleEpoch }
    /// Offered only while no circle has the movie shared or waiting to be shared.
    private var canOfferShare: Bool {
        model.isAuthenticated && !model.groups.isEmpty && !model.wishlistShares(for: movie.id).contains { $0.desired }
    }
    private var formattedReleaseDate: String {
        guard let releaseDate = displayed.releaseDate,
              let date = try? Self.releaseDateParsingStyle.parse(releaseDate) else {
            return NSLocalizedString("Not available", comment: "Movie release date fallback")
        }
        return date.formatted(Self.releaseDateDisplayStyle)
    }
    private struct StatsRequestKey: Hashable {
        let movieId: Int
        let group: UUID
        let completedSyncs: Int
        let demoRevision: Int
    }
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                ZStack(alignment: .bottomLeading) {
                    MovieArtwork(movie: displayed, backdrop: true).frame(height: 310)
                    LinearGradient(colors: [.clear, theme.canvas], startPoint: .center, endPoint: .bottom)
                    HStack(alignment: .bottom, spacing: 18) {
                        MovieArtwork(movie: displayed).frame(width: 114, height: 171).clipShape(.rect(cornerRadius: theme.radius(14)))
                        VStack(alignment: .leading, spacing: 8) {
                            Text(displayed.title).font(.system(.title, design: .serif).bold())
                            Text(displayed.year).foregroundStyle(.secondary)
                        }
                    }.padding(20)
                }
                VStack(alignment: .leading, spacing: 24) {
                    Button { log = true } label: {
                        Label("Log a movie viewing", systemImage: "ticket.fill").frame(maxWidth: .infinity).padding(.vertical, 6)
                    }.theaterPrimaryButton(theme: theme).accessibilityIdentifier("logVisit")
                    if !displayed.overview.isEmpty { Text(displayed.overview).foregroundStyle(.secondary).lineSpacing(5) }
                    let own = model.diaryEntries.filter { $0.movieId == movie.id }
                    if !own.isEmpty {
                        Label("You've seen this \(own.count) \(own.count == 1 ? "time" : "times")", systemImage: "checkmark.seal")
                            .foregroundStyle(theme.accent)
                    }
                    if displayed.releaseDate != nil || displayed.formattedRuntime != nil ||
                        displayed.genres?.contains(where: { !$0.isEmpty }) == true {
                        VStack(alignment: .leading, spacing: 10) {
                            if displayed.releaseDate != nil {
                                MovieDetailRow(title: "Release date", value: formattedReleaseDate, identifier: "movieReleaseDate")
                            }
                            if let runtime = displayed.formattedRuntime {
                                MovieDetailRow(title: "Runtime", value: runtime, identifier: "movieRuntime")
                            }
                            if let genres = displayed.genres?.filter({ !$0.isEmpty }), !genres.isEmpty {
                                MovieDetailRow(title: "Genres", value: genres.joined(separator: ", "), identifier: "movieGenres")
                            }
                        }
                        .accessibilityIdentifier("movieDetails")
                    }
                    MovieExtendedDetailsView(movieId: movie.id)
                        .id("\(model.identityId ?? "")/\(movie.id)")
                    if let group = model.group {
                        VStack(alignment: .leading, spacing: 16) {
                            Text("In \(model.directory.name(for: group))").font(.title2.bold())
                            if let stats, statsSignature == groupSignature {
                                if let rating = stats.averageRating {
                                    HStack(alignment: .firstTextBaseline) {
                                        Text(rating.formatted(.number.precision(.fractionLength(1)))).font(.system(size: 46, weight: .bold, design: .rounded))
                                        Text("★ / 5").foregroundStyle(theme.accent)
                                        Text("circle average").font(.caption).foregroundStyle(.secondary)
                                    }
                                } else { Text("No ratings yet").foregroundStyle(.secondary) }
                                memberSection("Seen it", members: stats.seen, icon: "eye.fill")
                                memberSection("Not seen yet", members: stats.notSeen, icon: "eye.slash")
                                ForEach(stats.reviews) { review in
                                    CircleFeedCard(item: review, audience: model.circleEpoch, onReactionsChange: { reactions in
                                        guard let index = self.stats?.reviews.firstIndex(where: { $0.id == review.id }) else { return }
                                        self.stats?.reviews[index].reactions = reactions
                                    }, onCommentsChange: { comments in
                                        guard let index = self.stats?.reviews.firstIndex(where: { $0.id == review.id }) else { return }
                                        self.stats?.reviews[index].comments = comments
                                    }) {
                                        FeedCard(item: review, allowsReviewExpansion: true, framed: false)
                                    }
                                }
                            } else {
                                Text(statsError ?? (model.isOnline ? "Loading circle reactions…" : "Connect to see current circle statistics."))
                                    .font(.subheadline).foregroundStyle(.secondary)
                            }
                        }
                    }
                    WishlistSharingView(movie: displayed)
                    TMDBAttribution()
                }.padding(.horizontal, 20)
            }
        }
        .theaterBackground()
        .navigationTitle(displayed.title).navigationBarTitleDisplayMode(.inline)
        .sheet(isPresented: $log) { LogVisitView(movie: displayed) }
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button {
                    model.toggleFavorite(displayed)
                } label: {
                    Image(systemName: isFavorite ? "heart.fill" : "heart")
                }
                .foregroundStyle(theme.accent)
                .accessibilityLabel(isFavorite ? "Remove from Favorites" : "Add to Favorites")
                .accessibilityIdentifier("toggleFavorite")
            }
            ToolbarItem(placement: .topBarTrailing) {
                Button {
                    let adding = !isWishlisted
                    model.toggleWishlist(displayed)
                    if adding && model.wishlist.contains(where: { $0.id == movie.id }) && canOfferShare,
                       let audience = model.wishlistAudience {
                        offerShare = WishlistShareOffer(movie: displayed, audience: audience)
                    }
                } label: {
                    Label(isWishlisted ? "On wishlist" : "Wishlist", systemImage: isWishlisted ? "gift.fill" : "gift")
                }
                .foregroundStyle(theme.accent)
                .accessibilityLabel(isWishlisted ? "Remove from wishlist" : "Save to wishlist")
                .accessibilityIdentifier("toggleWishlist")
            }
        }
        .sheet(item: $offerShare) { offer in
            WishlistCirclesSheet(movie: offer.movie, audience: offer.audience)
        }
        .task(id: movie.id) {
            fullMovie = await model.movie(movie.id)
        }
        // Refreshes after each completed sync keep the current reviews on screen until the new ones arrive,
        // so background syncs never flash the circle section back to its loading state.
        .task(id: StatsRequestKey(movieId: movie.id, group: groupSignature, completedSyncs: model.completedSyncs,
                                 demoRevision: model.isDemo ? model.revision : 0)) {
            let signature = groupSignature
            if statsSignature != signature { stats = nil; statsSignature = nil; statsError = nil }
            do {
                let result = try await model.stats(for: movie)
                guard !Task.isCancelled, signature == groupSignature else { return }
                statsSignature = signature
                stats = result
                statsError = nil
            } catch {
                guard !Task.isCancelled, signature == groupSignature else { return }
                if stats == nil { statsError = error.localizedDescription }
            }
        }
        .onChange(of: groupSignature) { _, _ in
            stats = nil; statsSignature = nil; statsError = nil
        }
    }
    private func memberSection(_ title: String, members: [Member], icon: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Label("\(title) · \(members.count)", systemImage: icon).font(.subheadline.bold())
            Text(members.isEmpty ? "No one yet" : members.map(\.displayName).joined(separator: ", "))
                .font(.subheadline).foregroundStyle(.secondary)
        }
    }
}
