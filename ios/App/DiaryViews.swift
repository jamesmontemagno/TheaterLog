import SwiftUI
import TheaterLogCore

struct DiaryView: View {
    private enum Destination: Hashable {
        case favorites
        case logMovie
    }

    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @Environment(\.scenePhase) private var scenePhase
    @State private var editing: AppModel.ViewingEdit?
    @State private var deleting: Viewing?
    @State private var sort = DiarySort.newestSeen
    @State private var showWrapped = false
    @State private var dismissedWrappedYear: Int?
    private var sortedEntries: [Viewing] { sort.sorted(model.diaryEntries, favoriteMovieIDs: model.favorites) }
    private var wrappedYear: Int { WrappedPresentation.defaultYear(.now) }
    private var wrappedDismissalKey: String {
        let identity = model.identityId ?? (model.isDemo ? "demo" : "anonymous")
        return "theaterlog.wrapped.dismissed.diary.\(identity).\(wrappedYear)"
    }
    private var hasWrappedEntries: Bool {
        model.diaryEntries.contains {
            !$0.deleted && Calendar.current.component(.year, from: $0.seenDate) >= WrappedPresentation.archiveStartYear
        }
    }
    private var years: [Int] {
        let values = Array(Set(sortedEntries.map { Calendar.current.component(.year, from: $0.seenDate) }))
        return values.sorted { sort == .oldestSeen ? $0 < $1 : $0 > $1 }
    }
    var body: some View {
        NavigationStack {
            List {
                Section {
                    let counts = DiaryMath.counts(model.diaryEntries)
                    HStack(spacing: 36) {
                        countLabel(counts.visits, label: "cinema visits")
                        countLabel(counts.movies, label: "unique films")
                        Spacer()
                    }.padding(.vertical, 12)
                }.listRowBackground(Color.clear)
                if hasWrappedEntries && dismissedWrappedYear != wrappedYear {
                    Section {
                        HStack(spacing: 4) {
                            Button { showWrapped = true } label: {
                                Label {
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text("Year in review · \(String(wrappedYear)) Wrapped")
                                            .foregroundStyle(.primary)
                                        Text(WrappedPresentation.inSeason(.now) ? "Your year in film is ready to play" : "Your year in film so far")
                                            .font(.subheadline).foregroundStyle(theme.secondary)
                                    }
                                } icon: {
                                    Image(systemName: "sparkles").foregroundStyle(theme.accent)
                                }
                                .frame(maxWidth: .infinity, alignment: .leading)
                            }
                            .accessibilityHint("Opens your year in review")
                            .accessibilityIdentifier("openDiaryWrapped")
                            Button { dismissWrappedBanner() } label: {
                                Image(systemName: "xmark").font(.caption.weight(.semibold))
                                    .frame(width: 44, height: 44)
                            }
                            .accessibilityLabel("Dismiss \(wrappedYear) Wrapped banner")
                            .accessibilityIdentifier("dismissDiaryWrapped")
                        }
                        .buttonStyle(.borderless)
                    }
                }
                Section {
                    NavigationLink(value: Destination.favorites) {
                        Label("Favorites · \(model.favorites.count) \(model.favorites.count == 1 ? "film" : "films")",
                              systemImage: "heart.fill")
                    }
                    .accessibilityIdentifier("openFavorites")
                } footer: {
                    Text("Every movie you've favorited, logged or not. The Favorites first sort only reorders visits.")
                }
                if !model.conflicts.isEmpty {
                    Section {
                        NavigationLink { ConflictView() } label: {
                            Label("\(model.conflicts.count) \(model.conflicts.count == 1 ? "change needs" : "changes need") your decision", systemImage: "exclamationmark.arrow.trianglehead.2.clockwise.rotate.90")
                                .foregroundStyle(theme.accent)
                        }
                    }
                }
                if model.liveEntries.isEmpty {
                    ContentUnavailableView("Your opening night awaits", systemImage: "ticket",
                        description: Text("Find a film in Discover, then log your first cinema visit. Repeat visits get their own ticket."))
                        .listRowBackground(Color.clear)
                }
                if sort.groupsByYear {
                    ForEach(years, id: \.self) { year in
                        let visits = sortedEntries.filter { Calendar.current.component(.year, from: $0.seenDate) == year }
                        Section {
                            diaryRows(visits)
                        } header: {
                            let counts = DiaryMath.counts(visits)
                            Text("\(String(year)) · \(counts.visits) \(counts.visits == 1 ? "visit" : "visits") · \(counts.movies) \(counts.movies == 1 ? "film" : "films")")
                        }
                    }
                } else if !sortedEntries.isEmpty {
                    Section {
                        diaryRows(sortedEntries)
                    } header: { Text("\(sort.title) · unrated last") }
                }
            }
            .scrollContentBackground(.hidden).theaterBackground()
            .navigationTitle("My Log")
            .navigationDestination(for: Destination.self) { destination in
                switch destination {
                case .favorites: FavoritesView()
                case .logMovie: SearchView(loggingMode: true, embeddedInNavigationStack: true)
                }
            }
            .navigationDestination(for: Movie.self) { MovieDetailView(movie: $0) }
            .refreshable { await model.sync() }
            .onAppear { sort = model.store.diarySort }
            .onChange(of: sort) { _, value in model.store.diarySort = value }
            .task(id: wrappedDismissalKey) { refreshWrappedDismissal() }
            .onChange(of: scenePhase) { _, phase in
                if phase == .active { refreshWrappedDismissal() }
            }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                HStack {
                    Spacer()
                    NavigationLink(value: Destination.logMovie) {
                        Label("Log Movie", systemImage: "plus")
                            .font(.headline)
                            .foregroundStyle(.primary)
                            .padding(.horizontal, 8)
                            .frame(minHeight: 48)
                    }
                    .buttonStyle(.glass)
                    .accessibilityIdentifier("openLogMovie")
                }
                .padding(.horizontal, 20)
                .padding(.top, 8)
                .padding(.bottom, 20)
            }
            .toolbar {
                ToolbarItem(placement: .topBarTrailing) {
                    Menu {
                        Picker("Sort log", selection: $sort) {
                            ForEach(DiarySort.allCases, id: \.self) { value in
                                Text(value.title).tag(value)
                            }
                        }
                    } label: {
                        Label("Sort log", systemImage: "arrow.up.arrow.down")
                    }
                    .foregroundStyle(theme.accent)
                    .accessibilityIdentifier("sortDiary")
                    .accessibilityValue(sort.title)
                }
                ToolbarItem(placement: .topBarTrailing) {
                    Button("Year in Review", systemImage: "sparkles") { showWrapped = true }
                    .foregroundStyle(theme.accent)
                    .accessibilityIdentifier("diaryYearInReview")
                }
                ToolbarItem(placement: .topBarTrailing) {
                    ShareLink(item: model.diaryExport) { Label("Export log", systemImage: "square.and.arrow.up") }
                        .foregroundStyle(theme.accent)
                }
            }
            .fullScreenCover(isPresented: $showWrapped) { WrappedView(kind: .diary) }
            .sheet(item: $editing) { edit in
                let entry = edit.original
                LogVisitView(movie: model.movies[entry.movieId] ?? Movie(id: entry.movieId, title: "Saved movie"), edit: edit)
            }
            .confirmationDialog("Delete this cinema visit?", isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }), titleVisibility: .visible) {
                Button("Delete visit", role: .destructive) {
                    if let deleting { model.deleteViewing(deleting) }
                    deleting = nil
                }
            } message: {
                let circles = deleting.map(model.circles) ?? []
                if !circles.isEmpty {
                    Text("It will be removed from your log and \(DiaryMath.joinNames(circles.map(model.directory.name))) after syncing. Deletion cannot be undone.")
                } else { Text("It will be removed from your log. Deletion cannot be undone.") }
            }
        }
    }
    private func refreshWrappedDismissal() {
        dismissedWrappedYear = UserDefaults.standard.bool(forKey: wrappedDismissalKey) ? wrappedYear : nil
    }
    private func dismissWrappedBanner() {
        UserDefaults.standard.set(true, forKey: wrappedDismissalKey)
        dismissedWrappedYear = wrappedYear
    }
    private func openEditor(_ entry: Viewing) {
        do { editing = try model.beginViewingEdit(entry) }
        catch { model.show(error) }
    }

    private func diaryRows(_ entries: [Viewing]) -> some View {
        ForEach(entries) { entry in
            Button { openEditor(entry) } label: {
                DiaryRow(entry: entry, movie: model.movies[entry.movieId],
                         pending: model.copies(of: entry).contains { copy in model.pending.contains { $0.entryId == copy.id } },
                         isFavorite: model.favorites.contains(entry.movieId),
                         showYear: !sort.groupsByYear)
            }
            .buttonStyle(.plain)
            .accessibilityIdentifier("diary-entry-\(entry.id)")
            .task(id: entry.movieId) {
                if model.movies[entry.movieId] == nil { _ = await model.movie(entry.movieId) }
            }
            .swipeActions {
                Button("Delete", role: .destructive) { deleting = entry }
                Button("Edit") { openEditor(entry) }.tint(theme.accent)
            }
        }
    }
    private func countLabel(_ count: Int, label: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(count.formatted()).font(.system(size: 38, weight: .bold, design: .rounded)).foregroundStyle(theme.accent)
            Text(label).font(.caption).foregroundStyle(.secondary)
        }
    }
}

struct FavoritesView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dynamicTypeSize) private var dynamicTypeSize
    private var columns: [GridItem] {
        dynamicTypeSize.isAccessibilitySize ? [GridItem(.flexible())] : [GridItem(.adaptive(minimum: 140), spacing: 18)]
    }
    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 18) {
                Text("Private to you on this device. Favorites aren't shared with your circle.")
                    .font(.subheadline).foregroundStyle(.secondary)
                if model.favoriteMovies.isEmpty {
                    ContentUnavailableView("No Favorites yet", systemImage: "heart",
                        description: Text("Open any movie and tap the heart to add it here, whether or not you've logged a visit."))
                        .accessibilityIdentifier("favoritesEmpty")
                }
                LazyVGrid(columns: columns, alignment: .leading, spacing: 24) {
                    ForEach(model.favoriteMovies) { movie in
                        NavigationLink(value: movie) { PosterCard(movie: movie) }
                            .buttonStyle(.plain)
                            .accessibilityIdentifier("favorite-movie-\(movie.id)")
                            .task(id: movie.id) {
                                if model.movies[movie.id] == nil { _ = await model.movie(movie.id) }
                            }
                    }
                }
                TMDBAttribution()
            }.padding(20)
        }
        .theaterBackground()
        .navigationTitle("Favorites")
    }
}

struct DiaryRow: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    let entry: Viewing
    let movie: Movie?
    let pending: Bool
    let isFavorite: Bool
    var showYear = false
    var body: some View {
        HStack(alignment: .top, spacing: 14) {
            if let movie {
                MovieArtwork(movie: movie).frame(width: 66, height: 99).clipShape(.rect(cornerRadius: theme.radius(10)))
            }
            VStack(alignment: .leading, spacing: 7) {
                Text(movie?.title ?? "Movie #\(entry.movieId)").font(.headline)
                HStack {
                    if let reaction = entry.reaction { Text("\(reaction.symbol) \(reaction.title)").font(.subheadline) }
                    RatingLabel(halfStars: entry.ratingHalfStars)
                }
                Text(entry.seenDate, format: showYear ? .dateTime.month(.abbreviated).day().year() : .dateTime.month(.abbreviated).day())
                    .font(.caption).foregroundStyle(.secondary)
                HStack(spacing: 6) {
                    if isFavorite {
                        Image(systemName: "heart.fill")
                            .accessibilityLabel("Favorite")
                    }
                    if let location = entry.location { Text(location).lineLimit(1) }
                    if pending { Image(systemName: "arrow.triangle.2.circlepath").accessibilityLabel("Waiting to sync") }
                }.font(.caption2).foregroundStyle(.secondary)
                let circles = model.circles(of: entry)
                if !circles.isEmpty {
                    Label("Shared with \(DiaryMath.joinNames(circles.map(model.directory.name)))", systemImage: "person.3.fill")
                        .font(.caption).foregroundStyle(.secondary)
                } else {
                    Label("Private", systemImage: "lock.fill").font(.caption).foregroundStyle(.secondary)
                }
            }
            Spacer(minLength: 0)
        }.padding(.vertical, 6)
    }
}

struct LogVisitView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @Environment(\.appTheme) private var theme
    let movie: Movie
    let edit: AppModel.ViewingEdit?
    private var editing: Viewing? { edit?.original }
    @State private var reaction: Reaction?
    @State private var rating = 0
    @State private var seenDate = Date.now
    @State private var review = ""
    @State private var location = ""
    @State private var atHome = false
    @State private var homeDetail = ""
    private var homeDetailTooLong: Bool { !ViewingLocation.isHomeDetailWithinLimit(homeDetail) }
    /// Circle IDs to share with; each gets its own linked copy of the visit.
    @State private var selected: Set<String> = []
    /// The circles as shown when the editor opened (or was last reviewed).
    @State private var shown: [TheaterLogCore.Group] = []
    @State private var loaded = false
    @State private var draftIdentity: String?
    private var liveCircles: [TheaterLogCore.Group] {
        guard let edit else { return [] }
        return ShareSets.circles(of: edit.original, in: edit.copies, directory: model.directory)
    }
    private var needsReview: Bool {
        shown.map(GroupAccessSignature.init) != model.groups.map(GroupAccessSignature.init) ||
            shown.map(\.name) != model.groups.map(\.name)
    }
    @State private var savingError: String?

    init(movie: Movie, edit: AppModel.ViewingEdit? = nil) {
        self.movie = movie; self.edit = edit
        let editing = edit?.original
        let editingLocation = editing?.location
        let startsAtHome = ViewingLocation.isHome(editingLocation)
        _reaction = State(initialValue: editing?.reaction)
        _rating = State(initialValue: editing?.ratingHalfStars ?? 0)
        _seenDate = State(initialValue: editing?.seenDate ?? .now)
        _review = State(initialValue: editing?.review ?? "")
        _location = State(initialValue: startsAtHome ? "Cinema" : editingLocation ?? (editing == nil ? "Cinema" : ""))
        _atHome = State(initialValue: startsAtHome)
        _homeDetail = State(initialValue: ViewingLocation.homeDetail(editingLocation) ?? "")
    }
    var body: some View {
        NavigationStack {
            Form {
                Section {
                    HStack(spacing: 16) {
                        MovieArtwork(movie: movie).frame(width: 64, height: 96).clipShape(.rect(cornerRadius: theme.radius(10)))
                        VStack(alignment: .leading, spacing: 4) {
                            Text(movie.title).font(.headline)
                            Text(editing == nil ? "Another night. A new memory." : "Make this memory yours.").font(.caption).foregroundStyle(.secondary)
                        }
                    }
                }.listRowBackground(Color.clear)
                Section("How did it feel?") {
                    HStack(spacing: 6) {
                        ForEach(Reaction.allCases, id: \.self) { value in
                            Button {
                                reaction = reaction == value ? nil : value
                            } label: {
                                VStack(spacing: 8) {
                                    Text(value.symbol).font(.largeTitle)
                                    Text(value.title).font(.caption)
                                }
                                .frame(maxWidth: .infinity).padding(.vertical, 10)
                                .background(reaction == value ? theme.accent.opacity(0.2) : .clear,
                                            in: .rect(cornerRadius: theme.radius(14)))
                            }
                            .buttonStyle(.plain)
                            .accessibilityAddTraits(reaction == value ? .isSelected : [])
                            .accessibilityIdentifier("reaction-\(value.rawValue)")
                        }
                    }
                }
                Section("The details · optional") {
                    Picker("Star rating", selection: $rating) {
                        Text("No rating").tag(0)
                        ForEach(1...10, id: \.self) { value in
                            Text("\((Double(value) / 2).formatted()) ★").tag(value)
                        }
                    }
                    DatePicker("Seen on", selection: $seenDate, in: ...Date.now, displayedComponents: .date)
                    Picker("Watched at", selection: $atHome) {
                        Text("At home").tag(true)
                        Text("At cinema").tag(false)
                    }
                    .pickerStyle(.segmented)
                    .accessibilityIdentifier("viewingLocationMode")
                    if atHome {
                        TextField("TV, disc or streaming service", text: $homeDetail)
                            .textInputAutocapitalization(.words)
                            .accessibilityIdentifier("visitHomeDetail")
                        if homeDetailTooLong {
                            Text("Shorten the at-home detail to enable Save.")
                                .font(.footnote)
                                .foregroundStyle(Color.red)
                                .accessibilityIdentifier("visitHomeDetailLimit")
                        }
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack {
                                ForEach(ViewingLocation.homeSuggestions, id: \.self) { suggestion in
                                    let isSelected = homeDetail.trimmingCharacters(in: .whitespacesAndNewlines)
                                        .caseInsensitiveCompare(suggestion) == .orderedSame
                                    Button {
                                        homeDetail = isSelected ? "" : suggestion
                                    } label: {
                                        Label(suggestion, systemImage: "checkmark")
                                            .labelStyle(HomeSuggestionLabelStyle(isSelected: isSelected))
                                    }
                                    .buttonStyle(.bordered)
                                    .tint(isSelected ? theme.accent : nil)
                                    .font(.caption)
                                    .accessibilityAddTraits(isSelected ? .isSelected : [])
                                    .accessibilityIdentifier("homeSuggestion-\(suggestion)")
                                }
                            }
                        }
                    } else {
                        TextField("Cinema or venue", text: $location)
                            .textInputAutocapitalization(.words)
                            .accessibilityIdentifier("visitLocation")
                        Text(location.count > 200
                             ? "Venue exceeds the 200-character limit. Shorten it to enable Save."
                             : "\(location.count.formatted()) / 200 characters")
                            .font(.footnote)
                            .foregroundStyle(location.count > 200 ? Color.red : Color.secondary)
                            .accessibilityIdentifier("visitLocationLimit")
                        if !model.recentLocations.isEmpty {
                            ScrollView(.horizontal, showsIndicators: false) {
                                HStack {
                                    ForEach(model.recentLocations, id: \.self) { place in
                                        Button(place) { location = place }.buttonStyle(.bordered).font(.caption)
                                    }
                                }
                            }
                        }
                    }
                    TextField("A few words to remember it…", text: $review, axis: .vertical)
                        .lineLimit(3...8)
                        .accessibilityIdentifier("visitReview")
                    Text(review.count > 4_000
                         ? "Review exceeds the 4,000-character limit. Shorten it to enable Save."
                         : "\(review.count.formatted()) / 4,000 characters")
                        .font(.footnote)
                        .foregroundStyle(review.count > 4_000 ? Color.red : Color.secondary)
                        .accessibilityIdentifier("visitReviewLimit")
                }
                Section {
                    if needsReview {
                        Label("Your circles changed. Review who can see this visit before saving.", systemImage: "exclamationmark.triangle")
                        Button("Review sharing") {
                            // Keep only circles whose roster is unchanged; anything else must be picked again.
                            let unchanged = Set(model.groups.filter { group in
                                shown.contains { GroupAccessSignature($0) == GroupAccessSignature(group) }
                            }.map(\.id))
                            selected.formIntersection(unchanged)
                            shown = model.groups
                        }
                    } else if shown.isEmpty {
                        Label("Private · only in your log", systemImage: "lock.fill")
                    } else {
                        ForEach(shown) { circle in
                            Toggle(isOn: Binding(
                                get: { selected.contains(circle.id) },
                                set: { if $0 { selected.insert(circle.id) } else { selected.remove(circle.id) } }
                            )) {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(model.directory.name(for: circle))
                                    if liveCircles.contains(where: { $0.key == circle.key }) {
                                        Text("Shared").font(.caption).foregroundStyle(.secondary)
                                    }
                                }
                            }
                            .accessibilityIdentifier("visitSharing-\(circle.id)")
                        }
                    }
                } header: {
                    Text("Share with circles")
                } footer: {
                    Text("Turn off every circle to keep it private. Shared visits include your reaction, rating, review, date, and location. Your log is saved on this device first; sharing happens when sync succeeds.")
                }
                if let savingError { Section { Text(savingError).foregroundStyle(.red) } }
            }
            .scrollContentBackground(theme.isRetro ? .hidden : .automatic)
            .theaterFormBackground(theme: theme)
            .keyboardDismissible()
            .navigationTitle(editing == nil ? "Log a movie viewing" : "Edit movie viewing").navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Save", systemImage: "checkmark") { save() }
                        .disabled(model.isBusy || needsReview || review.count > 4_000 || (!atHome && location.count > 200)
                                  || (atHome && homeDetailTooLong))
                        .accessibilityIdentifier("saveVisit")
                }
            }
            .onAppear {
                model.editingVisit = true
                if !loaded {
                    loaded = true
                    draftIdentity = edit == nil ? model.identityId : edit?.identityId
                    shown = model.groups
                    let initial = editing == nil ? [model.group].compactMap { $0 } : liveCircles
                    selected = Set(initial.map(\.id))
                }
            }
            .onDisappear { model.editingVisit = false }
        }
    }
    private func save() {
        guard !needsReview, draftIdentity == model.identityId else {
            savingError = "The audience changed. Review the visit before saving."
            return
        }
        var entry = editing ?? Viewing(movieId: movie.id)
        entry.reaction = reaction; entry.ratingHalfStars = rating == 0 ? nil : rating
        entry.seenDate = seenDate; entry.review = review.nilIfEmpty
        entry.location = atHome ? ViewingLocation.homeLocation(homeDetail) : location.nilIfEmpty
        entry.updatedAt = .now
        do {
            try model.save(entry, movie: movie, circles: shown.filter { selected.contains($0.id) }, editing: edit)
            dismiss()
        }
        catch { savingError = error.localizedDescription }
    }
}

/// Shows the checkmark only on the selected home suggestion chip.
private struct HomeSuggestionLabelStyle: LabelStyle {
    let isSelected: Bool
    func makeBody(configuration: Configuration) -> some View {
        HStack(spacing: 4) {
            if isSelected { configuration.icon }
            configuration.title
        }
    }
}

struct ConflictView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    var body: some View {
        List {
            Section {
                Text("No changes are silently overwritten. Sync first to obtain the latest server copy, then decide what to keep. Keeping your work creates a private visit; a server deletion is never undone.")
                    .font(.subheadline)
                Button("Sync now", systemImage: "arrow.clockwise") { Task { await model.sync() } }.disabled(model.isSyncing)
            }
            ForEach(model.conflicts) { mutation in
                Section(model.movies[mutation.write.movieId]?.title ?? "Cinema visit") {
                    Text(mutation.error ?? "This visit changed on another device.")
                    if let review = mutation.write.review { Text("Your review: \(review)").foregroundStyle(.secondary) }
                    Button("Keep my latest changes privately") { Task { await model.resolve(mutation, keepLocal: true) } }
                        .disabled(model.isSyncing || model.isBusy)
                    Button("Use server copy / discard local changes", role: .destructive) {
                        Task { await model.resolve(mutation, keepLocal: false) }
                    }.disabled(model.isSyncing || model.isBusy)
                }
            }
        }
        .scrollContentBackground(theme.isRetro ? .hidden : .automatic)
        .theaterFormBackground(theme: theme)
        .navigationTitle("Resolve changes")
    }
}
