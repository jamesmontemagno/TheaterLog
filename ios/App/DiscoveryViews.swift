import SwiftUI
import TheaterLogCore

struct FeedView: View {
    @Environment(AppModel.self) private var model
    @Binding var showSettings: Bool
    @State private var setup = false
    var body: some View {
        NavigationStack {
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 20) {
                    if let group = model.group {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("THE GOOD STUFF, TOGETHER").font(.caption.weight(.bold)).tracking(2).foregroundStyle(Color.cinemaGold)
                            Text(group.name).font(.system(.largeTitle, design: .serif).bold())
                            Text("\(group.members.count) people · a shared love of the big screen").foregroundStyle(.secondary)
                        }.padding(.vertical)
                        if model.feed.isEmpty {
                            ContentUnavailableView("The first ticket is yours", systemImage: "ticket",
                                description: Text("Search for a film and log a visit. Shared visits from your circle appear here."))
                        }
                        ForEach(model.feed) { item in
                            CircleFeedCard(item: item) {
                                NavigationLink(value: item.movie) { FeedCard(item: item, framed: false) }.buttonStyle(.plain)
                            }
                        }
                        if model.feedCursor != nil {
                            Button("Load earlier visits") { Task { await model.loadMoreFeed() } }
                                .buttonStyle(.glass).frame(maxWidth: .infinity)
                        }
                    } else {
                        VStack(alignment: .leading, spacing: 18) {
                            Image(systemName: "person.3.sequence.fill").font(.system(size: 56)).foregroundStyle(Color.cinemaGold)
                            Text("A little circle.\nA lot of cinema.").font(.system(.largeTitle, design: .serif).bold())
                            Text("Create a private group with your friends or join with an invite code. Your diary works on its own, too.")
                                .foregroundStyle(.secondary)
                            Button("Create or join a circle") { setup = true }.buttonStyle(.glassProminent)
                                .disabled(!model.isAuthenticated)
                        }.padding(.vertical, 48)
                    }
                    TMDBAttribution()
                }.padding(20)
            }
            .background(Color.cinemaBlack).navigationTitle("Your circle").navigationBarTitleDisplayMode(.inline)
            .refreshable { await model.sync() }
            .navigationDestination(for: Movie.self) { MovieDetailView(movie: $0) }
            .navigationDestination(isPresented: $showSettings) { SettingsView() }
            .toolbar {
                ToolbarItem(placement: .topBarLeading) {
                    Button { showSettings = true } label: {
                        Label("Settings", systemImage: "gearshape")
                    }
                    .accessibilityIdentifier("openSettings")
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button("Refresh", systemImage: "arrow.clockwise") { Task { await model.sync() } }
                        .disabled(model.isSyncing)
                }
            }
            .sheet(isPresented: $setup) { GroupSetupView() }
        }
    }
}

struct SearchView: View {
    private enum BrowseSection: String, CaseIterable {
        case upcoming = "Upcoming"
        case recent = "Recent Searches"
    }
    private struct SearchRequest: Hashable {
        let query: String
        let section: BrowseSection
    }
    @Environment(AppModel.self) private var model
    var loggingMode = false
    @State private var query = ""
    @State private var section: BrowseSection = .upcoming
    @State private var results: [Movie] = []
    @State private var loading = false
    @State private var more = false
    @State private var page = 1
    @State private var message: String?
    @State private var showingSavedUpcomingFallback = false
    private let columns = [GridItem(.adaptive(minimum: 140), spacing: 18)]
    private var displayedMovies: [Movie] {
        if query.trimmed.isEmpty {
            if loggingMode { return model.wishlist }
            if section == .recent { return model.cachedRecentSearchMovies() }
        }
        return results
    }
    private func upcomingMovies(_ movies: [Movie]) -> [Movie] {
        model.isDemo ? movies : MovieReleaseDate.filterCurrentAndUpcoming(movies)
    }
    private var sectionHeading: String {
        if loggingMode { return "ON YOUR RADAR" }
        if section == .recent { return "RECENT SEARCH RESULTS" }
        if model.isDemo { return "SAMPLE FILMS" }
        return showingSavedUpcomingFallback ? "SAVED FILMS" : "UPCOMING IN THEATERS"
    }
    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 18) {
                    if query.trimmed.isEmpty {
                        Text(loggingMode ? "What did you see?" : "Find your next\nbig-screen memory.")
                            .font(.system(.largeTitle, design: .serif).bold()).padding(.vertical, 20)
                        if loggingMode {
                            Text("Choose a saved film or search for a title. Every log creates a separate cinema visit.")
                                .foregroundStyle(.secondary)
                        } else {
                            Picker("Browse movies", selection: $section) {
                                ForEach(BrowseSection.allCases, id: \.self) { item in
                                    Text(item.rawValue).tag(item)
                                }
                            }
                            .pickerStyle(.segmented)
                            .accessibilityIdentifier("discoverSection")
                        }
                        Text(sectionHeading)
                            .font(.caption.bold()).tracking(2).foregroundStyle(Color.cinemaGold)
                    }
                    if let message, !query.trimmed.isEmpty || section == .upcoming {
                        Label(message, systemImage: "info.circle").font(.footnote).foregroundStyle(.secondary)
                    }
                    if loading && results.isEmpty { ProgressView("Finding films…").frame(maxWidth: .infinity) }
                    if loggingMode && query.trimmed.isEmpty && displayedMovies.isEmpty {
                        ContentUnavailableView("Nothing on your radar yet", systemImage: "heart",
                            description: Text("Search for a movie, open its details, and tap Wishlist to save it here."))
                    }
                    LazyVGrid(columns: columns, alignment: .leading, spacing: 24) {
                        ForEach(displayedMovies) { movie in
                            NavigationLink(value: movie) { PosterCard(movie: movie) }
                                .buttonStyle(.plain)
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
                    if more && (!query.trimmed.isEmpty || section == .upcoming) {
                        Button(loading ? "Loading…" : "More films") { Task { await loadMore() } }
                            .buttonStyle(.glass).disabled(loading).frame(maxWidth: .infinity)
                    }
                    TMDBAttribution()
                }.padding(20)
            }
            .background(Color.cinemaBlack)
            .navigationTitle(loggingMode ? "Log a movie viewing" : "Discover")
            .searchable(text: $query, prompt: "Search movies")
            .navigationDestination(for: Movie.self) { MovieDetailView(movie: $0) }
            .task(id: SearchRequest(query: query, section: section)) { await search() }
        }
    }
    private func search() async {
        let term = query.trimmed
        more = false; page = 1; message = nil; showingSavedUpcomingFallback = false
        results = term.isEmpty && !loggingMode ? [] : model.cachedSearch(term)
        if term.isEmpty && (loggingMode || section == .recent) { loading = false; return }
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
        } catch {
            guard !Task.isCancelled, query.trimmed == term else { return }
            loading = false
            if term.isEmpty {
                results = upcomingMovies(model.cachedSearch(""))
                showingSavedUpcomingFallback = true
            }
            message = results.isEmpty ? error.localizedDescription :
                "\(term.isEmpty ? "Showing saved films" : "Showing saved matches"). \(error.localizedDescription)"
            if let error = error as? APIError, error.status == 401 || error.status == 403 { await model.handle(error) }
        }
    }
    private func loadMore() async {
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

struct MovieDetailView: View {
    @Environment(AppModel.self) private var model
    let movie: Movie
    @State private var fullMovie: Movie?
    @State private var stats: MovieStats?
    @State private var statsSignature: GroupAccessSignature?
    @State private var statsError: String?
    @State private var log = false
    @State private var movieDetailsExpanded = false
    private static let releaseDateParsingStyle = Date.ISO8601FormatStyle().year().month().day()
    // Release dates are calendar dates; UTC prevents local time zones from shifting the day.
    private static let releaseDateDisplayStyle = Date.FormatStyle(
        date: .long, time: .omitted, timeZone: TimeZone(secondsFromGMT: 0)!)
    private var displayed: Movie { fullMovie ?? movie }
    private var isWishlisted: Bool { model.wishlist.contains { $0.id == movie.id } }
    private var isFavorite: Bool { model.favorites.contains(movie.id) }
    private var groupSignature: GroupAccessSignature { GroupAccessSignature(model.group) }
    private var formattedReleaseDate: String {
        guard let releaseDate = displayed.releaseDate,
              let date = try? Self.releaseDateParsingStyle.parse(releaseDate) else {
            return NSLocalizedString("Not available", comment: "Movie release date fallback")
        }
        return date.formatted(Self.releaseDateDisplayStyle)
    }
    private struct StatsRequestKey: Hashable {
        let movieId: Int
        let group: GroupAccessSignature
        let isSyncing: Bool
        let demoRevision: Int
    }
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                ZStack(alignment: .bottomLeading) {
                    MovieArtwork(movie: displayed, backdrop: true).frame(height: 310)
                    LinearGradient(colors: [.clear, .cinemaBlack], startPoint: .center, endPoint: .bottom)
                    HStack(alignment: .bottom, spacing: 18) {
                        MovieArtwork(movie: displayed).frame(width: 114, height: 171).clipShape(.rect(cornerRadius: 14))
                        VStack(alignment: .leading, spacing: 8) {
                            Text(displayed.title).font(.system(.title, design: .serif).bold())
                            Text(displayed.year).foregroundStyle(.secondary)
                        }
                    }.padding(20)
                }
                VStack(alignment: .leading, spacing: 24) {
                    Button { log = true } label: {
                        Label("Log a movie viewing", systemImage: "ticket.fill").frame(maxWidth: .infinity).padding(.vertical, 6)
                    }.buttonStyle(.glassProminent).accessibilityIdentifier("logVisit")
                    if !displayed.overview.isEmpty { Text(displayed.overview).foregroundStyle(.secondary).lineSpacing(5) }
                    let own = model.liveEntries.filter { $0.movieId == movie.id }
                    if !own.isEmpty {
                        Label("You've seen this \(own.count) \(own.count == 1 ? "time" : "times")", systemImage: "checkmark.seal")
                            .foregroundStyle(Color.cinemaGold)
                    }
                    DisclosureGroup(isExpanded: $movieDetailsExpanded) {
                        VStack(alignment: .leading, spacing: 10) {
                            detailRow("Release date", value: formattedReleaseDate, identifier: "movieReleaseDate")
                            if let runtime = displayed.formattedRuntime {
                                detailRow("Runtime", value: runtime, identifier: "movieRuntime")
                            }
                            if let genres = displayed.genres?.filter({ !$0.isEmpty }), !genres.isEmpty {
                                detailRow("Genres", value: genres.joined(separator: ", "), identifier: "movieGenres")
                            }
                        }
                        .padding(.top, 8)
                    } label: {
                        Text("Movie details")
                            .accessibilityIdentifier("movie-details-disclosure")
                    }
                    if let group = model.group {
                        VStack(alignment: .leading, spacing: 16) {
                            Text("In \(group.name)").font(.title2.bold())
                            if let stats, statsSignature == groupSignature {
                                if let rating = stats.averageRating {
                                    HStack(alignment: .firstTextBaseline) {
                                        Text(rating.formatted(.number.precision(.fractionLength(1)))).font(.system(size: 46, weight: .bold, design: .rounded))
                                        Text("★ / 5").foregroundStyle(Color.cinemaGold)
                                        Text("circle average").font(.caption).foregroundStyle(.secondary)
                                    }
                                } else { Text("No ratings yet").foregroundStyle(.secondary) }
                                memberSection("Seen it", members: stats.seen, icon: "eye.fill")
                                memberSection("Not seen yet", members: stats.notSeen, icon: "eye.slash")
                                ForEach(stats.reviews) { review in
                                    CircleFeedCard(item: review, onReactionsChange: { reactions in
                                        guard let index = self.stats?.reviews.firstIndex(where: { $0.id == review.id }) else { return }
                                        self.stats?.reviews[index].reactions = reactions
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
                    TMDBAttribution()
                }.padding(.horizontal, 20)
            }
        }
        .background(Color.cinemaBlack)
        .navigationTitle(displayed.title).navigationBarTitleDisplayMode(.inline)
        .sheet(isPresented: $log) { LogVisitView(movie: displayed) }
        .toolbar {
            ToolbarItem(placement: .topBarTrailing) {
                Button {
                    model.toggleFavorite(displayed.id)
                } label: {
                    Image(systemName: isFavorite ? "bookmark.fill" : "bookmark")
                }
                .accessibilityLabel(isFavorite ? "Remove from Favorites" : "Add to Favorites")
                .accessibilityIdentifier("toggleFavorite")
            }
            ToolbarItem(placement: .topBarTrailing) {
                Button {
                    model.toggleWishlist(displayed)
                } label: {
                    Label(isWishlisted ? "Saved" : "Wishlist", systemImage: isWishlisted ? "heart.fill" : "heart")
                }
                .accessibilityLabel(isWishlisted ? "Remove from wishlist" : "Save to wishlist")
                .accessibilityIdentifier("toggleWishlist")
            }
        }
        .task(id: StatsRequestKey(movieId: movie.id, group: groupSignature, isSyncing: model.isSyncing,
                                 demoRevision: model.isDemo ? model.revision : 0)) {
            stats = nil
            statsSignature = nil
            statsError = nil
            let signature = groupSignature
            fullMovie = await model.movie(movie.id)
            guard !Task.isCancelled else { return }
            do {
                let result = try await model.stats(for: displayed)
                guard !Task.isCancelled, signature == groupSignature else { return }
                statsSignature = signature
                stats = result
            } catch {
                guard !Task.isCancelled, signature == groupSignature else { return }
                statsError = error.localizedDescription
            }
        }
        .onChange(of: groupSignature) { _, _ in
            stats = nil; statsSignature = nil; statsError = nil
        }
    }
    private func detailRow(_ title: String, value: String, identifier: String) -> some View {
        let label = NSLocalizedString(title, comment: "Movie detail field label")
        return HStack {
            Text(label).accessibilityHidden(true)
            Spacer()
            Text(value).foregroundStyle(.secondary).accessibilityHidden(true)
        }
        .font(.subheadline)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text("\(label): \(value)"))
        .accessibilityIdentifier(identifier)
    }
    private func memberSection(_ title: String, members: [Member], icon: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Label("\(title) · \(members.count)", systemImage: icon).font(.subheadline.bold())
            Text(members.isEmpty ? "No one yet" : members.map(\.displayName).joined(separator: ", "))
                .font(.subheadline).foregroundStyle(.secondary)
        }
    }
}
