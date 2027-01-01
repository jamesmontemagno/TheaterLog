import Foundation

// Year in review ("Wrapped"). Mirrors shared/TheaterLog.Contracts/WrappedModels.cs (the backend's circle summary
// contract and computation) and maui/TheaterLog.Client/WrappedPresentation.cs (diary summary and story cards).

/// A year in review for one diary or one circle. Ratings are in stars. Lists are ranked and bounded; `members` is only
/// filled for a circle. `minutes` and `genres` are diary-only; `emojiReactions`, `replies` and `mostTalkedAbout` are
/// circle-only.
public struct Wrapped: Codable, Sendable {
    public var year: Int
    public var visits: Int
    public var films: Int
    /// Visits per month, January first (always 12 entries).
    public var months: [Int]
    public var cinemaVisits: Int
    public var homeVisits: Int
    /// Named cinemas, most visits first.
    public var cinemas: [WrappedTally]
    /// How people watched at home (for example Netflix or TV), most visits first.
    public var homeWays: [WrappedTally]
    public var ratedVisits: Int
    public var averageRating: Double?
    /// Each person's best rating of a film, averaged across the people who rated it.
    public var topRated: [WrappedFilm]
    /// Films with more than one visit, ranked by people, then visits.
    public var mostWatched: [WrappedFilm]
    /// The loggers' own reaction keys, most used first.
    public var reactions: [WrappedTally]
    public var reviews: Int
    public var first: WrappedMoment?
    public var latest: WrappedMoment?
    public var members: [WrappedMember]
    public var minutes: Int?
    public var genres: [WrappedTally]?
    public var emojiReactions: Int
    public var replies: Int
    public var mostTalkedAbout: FeedItem?
}

public struct WrappedTally: Codable, Sendable, Hashable {
    public var name: String
    public var count: Int
    public init(name: String, count: Int) { self.name = name; self.count = count }
}

public struct WrappedFilm: Codable, Sendable, Hashable {
    public var movie: Movie
    public var visits: Int
    /// Distinct people who logged the film.
    public var viewers: Int
    /// People who rated it.
    public var ratings: Int
    public var averageRating: Double?
}

public struct WrappedMember: Codable, Sendable, Hashable {
    public var identityId: String
    public var displayName: String
    public var visits: Int
    public var films: Int
    public var averageRating: Double?
    /// Their highest-rated film of the year, if they rated any.
    public var favorite: Movie?
}

public struct WrappedMoment: Codable, Sendable, Hashable {
    public var movie: Movie
    public var seenDate: Date
    public var displayName: String
}

/// One logged visit counted by `WrappedMath.compute`.
public struct WrappedVisit: Sendable {
    public var personId: String
    public var personName: String
    public var viewingId: String
    public var movieId: Int
    public var seenDate: Date
    public var ratingHalfStars: Int?
    public var reaction: String?
    public var review: String?
    public var location: String?
    public var updatedAt: Date

    public init(personId: String, personName: String, viewingId: String, movieId: Int, seenDate: Date,
                ratingHalfStars: Int?, reaction: String?, review: String?, location: String?, updatedAt: Date) {
        self.personId = personId; self.personName = personName; self.viewingId = viewingId; self.movieId = movieId
        self.seenDate = seenDate; self.ratingHalfStars = ratingHalfStars; self.reaction = reaction; self.review = review
        self.location = location; self.updatedAt = updatedAt
    }
}

public enum WrappedMath {
    public static let topCount = 5
    public static let placeCount = 3
    private static let reactionOrder = ["amazing", "liked", "fine", "disliked"]

    /// Builds a summary of the visits that fall in `year` in `timeZone`. `movie` supplies metadata; runtimes and genres
    /// are totalled only when present. With `members`, people are ranked by visits, films, then first appearance.
    public static func compute(year: Int, timeZone: TimeZone, visits: [WrappedVisit], movie: (Int) -> Movie,
                               members: Bool) -> Wrapped {
        let calendar = gregorian(timeZone)
        let list = visits.filter { calendar.component(.year, from: $0.seenDate) == year }
        var order: [String: Int] = [:]
        for visit in list where order[visit.personId] == nil { order[visit.personId] = order.count }
        var months = Array(repeating: 0, count: 12)
        for visit in list { months[calendar.component(.month, from: visit.seenDate) - 1] += 1 }

        struct Film { var movieId: Int; var visits: Int; var viewers: Int; var ratings: Int; var average: Double?; var latest: Date }
        var movieOrder: [Int] = []
        var byMovie: [Int: [WrappedVisit]] = [:]
        for visit in list {
            if byMovie[visit.movieId] == nil { movieOrder.append(visit.movieId) }
            byMovie[visit.movieId, default: []].append(visit)
        }
        let films = movieOrder.map { id -> Film in
            let group = byMovie[id]!
            var best: [String: Int] = [:]
            for visit in group {
                guard let rating = rated(visit.ratingHalfStars) else { continue }
                best[visit.personId] = max(best[visit.personId] ?? 0, rating)
            }
            let average = best.isEmpty ? nil : Double(best.values.reduce(0, +)) / Double(best.count) / 2
            return Film(movieId: id, visits: group.count, viewers: Set(group.map(\.personId)).count, ratings: best.count,
                        average: average, latest: group.map(\.seenDate).max()!)
        }
        func film(_ f: Film) -> WrappedFilm {
            WrappedFilm(movie: movie(f.movieId), visits: f.visits, viewers: f.viewers, ratings: f.ratings, averageRating: f.average)
        }
        let topRated = films.filter { $0.average != nil }.sorted { a, b in
            if a.average! != b.average! { return a.average! > b.average! }
            if a.ratings != b.ratings { return a.ratings > b.ratings }
            if a.visits != b.visits { return a.visits > b.visits }
            if a.latest != b.latest { return a.latest > b.latest }
            return a.movieId < b.movieId
        }.prefix(topCount).map(film)
        let mostWatched = films.filter { $0.visits > 1 }.sorted { a, b in
            if a.viewers != b.viewers { return a.viewers > b.viewers }
            if a.visits != b.visits { return a.visits > b.visits }
            if a.latest != b.latest { return a.latest > b.latest }
            return a.movieId < b.movieId
        }.prefix(topCount).map(film)

        var people: [WrappedMember] = []
        if members {
            var byPerson: [String: [WrappedVisit]] = [:]
            for visit in list { byPerson[visit.personId, default: []].append(visit) }
            people = byPerson.map { id, visits in
                let ratedVisits = visits.filter { rated($0.ratingHalfStars) != nil }
                var favorites: [Int: (best: Int, latest: Date)] = [:]
                for visit in ratedVisits {
                    let current = favorites[visit.movieId]
                    favorites[visit.movieId] = (max(current?.best ?? 0, visit.ratingHalfStars!),
                                                max(current?.latest ?? .distantPast, visit.seenDate))
                }
                let favorite = favorites.sorted { a, b in
                    if a.value.best != b.value.best { return a.value.best > b.value.best }
                    if a.value.latest != b.value.latest { return a.value.latest > b.value.latest }
                    return a.key < b.key
                }.first?.key
                let average = ratedVisits.isEmpty ? nil
                    : Double(ratedVisits.map { $0.ratingHalfStars! }.reduce(0, +)) / Double(ratedVisits.count) / 2
                return WrappedMember(identityId: id, displayName: visits.last!.personName, visits: visits.count,
                                     films: Set(visits.map(\.movieId)).count, averageRating: average,
                                     favorite: favorite.map(movie))
            }.sorted { a, b in
                if a.visits != b.visits { return a.visits > b.visits }
                if a.films != b.films { return a.films > b.films }
                return order[a.identityId]! < order[b.identityId]!
            }
        }

        // Tallies read visits oldest first, so a label's first spelling doesn't depend on the caller's order.
        let chronological = list.sorted { a, b in
            if a.seenDate != b.seenDate { return a.seenDate < b.seenDate }
            if a.updatedAt != b.updatedAt { return a.updatedAt < b.updatedAt }
            return a.viewingId < b.viewingId
        }
        let home = chronological.filter { ViewingLocation.isHome($0.location) }
        let ratings = list.compactMap { rated($0.ratingHalfStars) }
        func moment(_ visit: WrappedVisit?) -> WrappedMoment? {
            visit.map { WrappedMoment(movie: movie($0.movieId), seenDate: $0.seenDate, displayName: $0.personName) }
        }
        let runtimes = list.compactMap { movie($0.movieId).runtime }.filter { $0 > 0 }
        var reactionCounts: [String: Int] = [:]
        for visit in list {
            guard let reaction = visit.reaction, !reaction.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { continue }
            reactionCounts[reaction, default: 0] += 1
        }
        let reactions = reactionCounts.map { WrappedTally(name: $0.key, count: $0.value) }.sorted { a, b in
            if a.count != b.count { return a.count > b.count }
            let left = reactionOrder.firstIndex(of: a.name) ?? reactionOrder.count
            let right = reactionOrder.firstIndex(of: b.name) ?? reactionOrder.count
            return left != right ? left < right : a.name < b.name
        }
        let cinemas = chronological.filter { !ViewingLocation.isHome($0.location) }
            .compactMap { $0.location?.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty && $0.caseInsensitiveCompare("Cinema") != .orderedSame }

        return Wrapped(
            year: year, visits: list.count, films: films.count, months: months,
            cinemaVisits: list.count - home.count, homeVisits: home.count,
            cinemas: tally(cinemas, limit: placeCount),
            homeWays: tally(home.compactMap { ViewingLocation.homeDetail($0.location) }, limit: placeCount),
            ratedVisits: ratings.count,
            averageRating: ratings.isEmpty ? nil : Double(ratings.reduce(0, +)) / Double(ratings.count) / 2,
            topRated: Array(topRated), mostWatched: Array(mostWatched), reactions: reactions,
            reviews: list.filter { !($0.review ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }.count,
            first: moment(chronological.first), latest: moment(chronological.last), members: people,
            minutes: runtimes.isEmpty ? nil : runtimes.reduce(0, +),
            genres: tally(chronological.flatMap { movie($0.movieId).genres ?? [] }, limit: topCount),
            emojiReactions: 0, replies: 0, mostTalkedAbout: nil)
    }

    static func gregorian(_ timeZone: TimeZone) -> Calendar {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = timeZone
        return calendar
    }

    private static func rated(_ halfStars: Int?) -> Int? {
        guard let halfStars, (1...10).contains(halfStars) else { return nil }
        return halfStars
    }

    /// Case-insensitive counts, labeled with the earliest spelling; ties sort by name.
    private static func tally(_ names: [String], limit: Int) -> [WrappedTally] {
        var labels: [String: String] = [:]
        var counts: [String: Int] = [:]
        for name in names {
            let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !trimmed.isEmpty else { continue }
            let key = trimmed.lowercased()
            if labels[key] == nil { labels[key] = trimmed }
            counts[key, default: 0] += 1
        }
        return counts.map { WrappedTally(name: labels[$0.key]!, count: $0.value) }.sorted { a, b in
            if a.count != b.count { return a.count > b.count }
            return a.name.caseInsensitiveCompare(b.name) == .orderedAscending
        }.prefix(limit).map { $0 }
    }
}

public enum WrappedKind: String, Sendable, Hashable { case diary, circle }

/// One line on a Wrapped card, optionally with the film's poster.
public struct WrappedRow: Sendable, Hashable {
    public var title: String
    public var detail: String
    public var movie: Movie?
    public init(_ title: String, _ detail: String, movie: Movie? = nil) {
        self.title = title; self.detail = detail; self.movie = movie
    }
}

/// One full-screen Wrapped story card: a small eyebrow, a big headline and caption, ranked rows and, for the busiest
/// month, the visits in each month (January first).
public struct WrappedSlide: Sendable, Hashable, Identifiable {
    public var id: String
    public var eyebrow: String
    public var headline: String
    public var caption: String?
    public var rows: [WrappedRow]
    public var months: [Int]?

    public init(id: String, eyebrow: String, headline: String, caption: String?, rows: [WrappedRow] = [], months: [Int]? = nil) {
        self.id = id; self.eyebrow = eyebrow; self.headline = headline; self.caption = caption; self.rows = rows
        self.months = months
    }

    /// Everything on the card in reading order, for VoiceOver.
    public var accessibilityText: String {
        ([eyebrow, headline, caption ?? ""] + rows.map { "\($0.title), \($0.detail)" })
            .filter { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
            .joined(separator: ". ")
    }
}

/// Year in review for the diary (computed on the device) and story cards for both the diary and a circle's
/// server-computed summary. Wrapped season runs through December and January; January looks back at last year.
public enum WrappedPresentation {
    public static let archiveStartYear = 2026

    public static func inSeason(_ now: Date, calendar: Calendar = .current) -> Bool {
        [12, 1].contains(calendar.component(.month, from: now))
    }

    /// The year to show by default: the current year, or last year during January.
    public static func defaultYear(_ now: Date, calendar: Calendar = .current) -> Int {
        let year = calendar.component(.year, from: now)
        return max(archiveStartYear, calendar.component(.month, from: now) == 1 ? year - 1 : year)
    }

    /// The default year and every year with a diary visit, newest first.
    public static func diaryYears(_ entries: [Viewing], timeZone: TimeZone = .current, now: Date) -> [Int] {
        let calendar = WrappedMath.gregorian(timeZone)
        let latestYear = defaultYear(now, calendar: calendar)
        let years = Set(entries.filter { !$0.deleted }
            .map { calendar.component(.year, from: $0.seenDate) }
            .filter { $0 >= archiveStartYear && $0 <= latestYear })
            .union([latestYear])
        return years.sorted(by: >)
    }

    /// The latest year with a diary visit, up to the default year; the default year when there is none.
    public static func diaryStartYear(_ entries: [Viewing], timeZone: TimeZone = .current, now: Date) -> Int {
        let calendar = WrappedMath.gregorian(timeZone)
        let year = defaultYear(now, calendar: calendar)
        let logged = Set(entries.filter { !$0.deleted }
            .map { calendar.component(.year, from: $0.seenDate) }
            .filter { $0 >= archiveStartYear })
        return logged.contains(year) ? year : logged.filter { $0 < year }.max() ?? year
    }

    /// The archive from 2026 through the default year; circles may have visits from before you joined.
    public static func circleYearChoices(_ now: Date, calendar: Calendar = .current) -> [Int] {
        let year = defaultYear(now, calendar: calendar)
        return Array(stride(from: year, through: archiveStartYear, by: -1))
    }

    /// The UTC offset sent with a circle request; year boundaries use the offset on January 1.
    public static func offsetMinutes(year: Int, timeZone: TimeZone = .current) -> Int {
        let calendar = WrappedMath.gregorian(timeZone)
        let start = calendar.date(from: DateComponents(year: year, month: 1, day: 1)) ?? .now
        return timeZone.secondsFromGMT(for: start) / 60
    }

    /// Your diary's year: one visit per log (copies shared with several circles count once).
    public static func diary(_ entries: [Viewing], movies: [Int: Movie], year: Int, timeZone: TimeZone = .current) -> Wrapped {
        WrappedMath.compute(year: year, timeZone: timeZone, visits: ShareSets.collapse(entries).map {
            WrappedVisit(personId: "me", personName: "You", viewingId: $0.id, movieId: $0.movieId, seenDate: $0.seenDate,
                         ratingHalfStars: $0.ratingHalfStars, reaction: $0.reaction?.rawValue, review: $0.review,
                         location: $0.location, updatedAt: $0.updatedAt)
        }, movie: { movies[$0] ?? Movie(id: $0, title: "Movie #\($0)") }, members: false)
    }

    /// A circle's year from loaded feed visits; demo mode uses this in place of the server query.
    public static func circle(feed: [FeedItem], group: Group, year: Int, timeZone: TimeZone = .current) -> Wrapped {
        let calendar = WrappedMath.gregorian(timeZone)
        let items = feed.filter { calendar.component(.year, from: $0.seenDate) == year }
        let roster = group.members.map(\.identityId)
        var movies: [Int: Movie] = [:]
        for item in items where movies[item.movie.id] == nil {
            var movie = item.movie
            movie.runtime = nil
            movie.genres = nil
            movies[movie.id] = movie
        }
        let visits = items.sorted { a, b in
            let left = roster.firstIndex(of: a.identityId) ?? roster.count
            let right = roster.firstIndex(of: b.identityId) ?? roster.count
            return left != right ? left < right : a.seenDate < b.seenDate
        }.map {
            WrappedVisit(personId: $0.identityId, personName: $0.displayName, viewingId: $0.id, movieId: $0.movie.id,
                         seenDate: $0.seenDate, ratingHalfStars: $0.ratingHalfStars, reaction: $0.reaction?.rawValue,
                         review: $0.review, location: $0.location, updatedAt: $0.updatedAt)
        }
        var wrapped = WrappedMath.compute(year: year, timeZone: timeZone, visits: visits,
                                          movie: { movies[$0] ?? Movie(id: $0, title: "Movie #\($0)") }, members: true)
        wrapped.minutes = nil
        wrapped.genres = nil
        wrapped.emojiReactions = items.reduce(0) { $0 + $1.reactions.count }
        wrapped.replies = items.reduce(0) { $0 + $1.comments.count }
        wrapped.mostTalkedAbout = items.filter { !$0.reactions.isEmpty || !$0.comments.isEmpty }.sorted { a, b in
            let left = a.reactions.count + a.comments.count, right = b.reactions.count + b.comments.count
            if left != right { return left > right }
            if a.comments.count != b.comments.count { return a.comments.count > b.comments.count }
            if a.updatedAt != b.updatedAt { return a.updatedAt > b.updatedAt }
            return a.id < b.id
        }.first
        return wrapped
    }

    public static func slides(_ wrapped: Wrapped, kind: WrappedKind, timeZone: TimeZone = .current,
                              circleName: String? = nil, me: String? = nil, locale: Locale = .current) -> [WrappedSlide] {
        let circle = kind == .circle
        let format = Format(locale: locale, timeZone: timeZone)
        let year = String(wrapped.year)
        let name = circleName ?? "Your circle"
        if wrapped.visits == 0 {
            return [WrappedSlide(id: "empty", eyebrow: circle ? "\(name) · \(year)" : "Your \(year) in film",
                                 headline: "No visits yet",
                                 caption: circle ? "Visits shared with this circle in \(year) appear here."
                                     : "Log a movie and your year in review starts here.")]
        }
        var slides: [WrappedSlide] = []
        var extra = ""
        if let minutes = wrapped.minutes, minutes > 0 {
            extra = minutes >= 60 ? " · about \(format.count(minutes / 60, "hour", "hours"))"
                : " · \(format.count(minutes, "minute", "minutes"))"
        }
        slides.append(circle
            ? WrappedSlide(id: "intro", eyebrow: "\(name) · \(year)", headline: format.count(wrapped.visits, "shared visit", "shared visits"),
                           caption: "\(format.count(wrapped.films, "film", "films")) · \(format.count(wrapped.members.count, "person", "people")) logged")
            : WrappedSlide(id: "intro", eyebrow: "Your \(year) in film", headline: format.count(wrapped.visits, "visit", "visits"),
                           caption: format.count(wrapped.films, "film", "films") + extra))

        var busiest = 0
        for month in 1..<12 where wrapped.months[month] > wrapped.months[busiest] { busiest = month }
        slides.append(WrappedSlide(id: "months", eyebrow: "Busiest month", headline: format.monthName(busiest),
                                   caption: format.count(wrapped.months[busiest], "visit", "visits"), months: wrapped.months))

        let places = wrapped.cinemas.map { WrappedRow($0.name, format.count($0.count, "visit", "visits")) }
            + wrapped.homeWays.map { WrappedRow($0.name, format.count($0.count, "visit", "visits") + " at home") }
        let share = Int((Double(wrapped.cinemaVisits) * 100 / Double(wrapped.visits)).rounded(.toNearestOrAwayFromZero))
        slides.append(WrappedSlide(id: "places", eyebrow: circle ? "Where the circle watched" : "Where you watched",
                                   headline: "\(share)% at the cinema",
                                   caption: "\(format.count(wrapped.cinemaVisits, "visit", "visits")) at the cinema · \(wrapped.homeVisits) at home",
                                   rows: places))

        if let best = wrapped.topRated.first {
            slides.append(WrappedSlide(id: "topRated", eyebrow: "Top rated", headline: best.movie.title,
                                       caption: rating(best, circle, format),
                                       rows: wrapped.topRated.map { WrappedRow($0.movie.title, rating($0, circle, format), movie: $0.movie) }))
        }
        if let top = wrapped.mostWatched.first {
            slides.append(WrappedSlide(id: "mostWatched", eyebrow: circle ? "Watched together" : "On repeat", headline: top.movie.title,
                                       caption: watched(top, circle, format),
                                       rows: wrapped.mostWatched.map { WrappedRow($0.movie.title, watched($0, circle, format), movie: $0.movie) }))
        }
        if circle, let lead = wrapped.members.first {
            slides.append(WrappedSlide(
                id: "members", eyebrow: "Biggest moviegoers", headline: person(lead.identityId, lead.displayName, me),
                caption: "\(format.count(lead.visits, "visit", "visits")) · \(format.count(lead.films, "film", "films"))",
                rows: wrapped.members.map { member in
                    WrappedRow(person(member.identityId, member.displayName, me), [
                        format.count(member.visits, "visit", "visits"), format.count(member.films, "film", "films"),
                        member.averageRating.map { "★ \(format.stars($0)) average" },
                        member.favorite.map { "Favorite: \($0.title)" }
                    ].compactMap { $0 }.joined(separator: " · "), movie: member.favorite)
                }))
        }
        if let genres = wrapped.genres, let top = genres.first {
            slides.append(WrappedSlide(id: "genres", eyebrow: "Top genres", headline: top.name,
                                       caption: format.count(top.count, "visit", "visits"),
                                       rows: genres.map { WrappedRow($0.name, format.count($0.count, "visit", "visits")) }))
        }
        if let feelings = feelings(wrapped, circle, format) { slides.append(feelings) }
        if circle && wrapped.emojiReactions + wrapped.replies > 0 {
            var rows: [WrappedRow] = []
            if let talked = wrapped.mostTalkedAbout {
                let whose = me != nil && talked.identityId == me ? "Your visit" : "\(talked.displayName)'s visit"
                rows.append(WrappedRow("Most talked about: \(talked.movie.title)",
                                       "\(whose) · \(format.count(talked.reactions.count, "reaction", "reactions")) · "
                                           + format.count(talked.comments.count, "reply", "replies"), movie: talked.movie))
            }
            slides.append(WrappedSlide(id: "chatter", eyebrow: "Circle chatter",
                                       headline: format.count(wrapped.emojiReactions, "reaction", "reactions"),
                                       caption: format.count(wrapped.replies, "reply", "replies"), rows: rows))
        }
        if let first = wrapped.first {
            var rows = [moment("First", first, circle, format)]
            if let latest = wrapped.latest, latest.seenDate != first.seenDate || latest.movie.id != first.movie.id {
                rows.append(moment("Latest", latest, circle, format))
            }
            slides.append(WrappedSlide(id: "moments", eyebrow: "First and latest", headline: first.movie.title,
                                       caption: "Opened the year on \(format.day(first.seenDate))", rows: rows))
        }
        slides.append(WrappedSlide(id: "outro", eyebrow: "That's a wrap", headline: "Here's to \(wrapped.year + 1)",
                                   caption: circle ? "Thanks for sharing the big screen with \(name)."
                                       : "Keep logging every visit, at home or at the cinema."))
        return slides
    }

    private static func feelings(_ wrapped: Wrapped, _ circle: Bool, _ format: Format) -> WrappedSlide? {
        var rows: [WrappedRow] = []
        if let average = wrapped.averageRating {
            rows.append(WrappedRow("Average rating",
                                   "★ \(format.stars(average)) across \(format.count(wrapped.ratedVisits, "rated visit", "rated visits"))"))
        }
        if wrapped.reviews > 0 { rows.append(WrappedRow("Reviews written", format.number(wrapped.reviews))) }
        rows += wrapped.reactions.dropFirst().map { WrappedRow(reaction($0.name), format.count($0.count, "visit", "visits")) }
        if let top = wrapped.reactions.first {
            return WrappedSlide(id: "feelings", eyebrow: "How it felt", headline: reaction(top.name),
                                caption: circle ? format.count(top.count, "visit", "visits")
                                    : "\(format.count(top.count, "visit", "visits")) felt this way", rows: rows)
        }
        guard let lead = rows.first else { return nil }
        return WrappedSlide(id: "feelings", eyebrow: "How it felt", headline: lead.detail, caption: lead.title,
                            rows: Array(rows.dropFirst()))
    }

    private static func reaction(_ key: String) -> String {
        guard let reaction = Reaction(rawValue: key) else { return key }
        return "\(reaction.symbol) \(reaction.title)"
    }

    private static func rating(_ film: WrappedFilm, _ circle: Bool, _ format: Format) -> String {
        circle ? "★ \(format.stars(film.averageRating ?? 0)) average · \(format.count(film.ratings, "rating", "ratings"))"
            : "★ \(format.stars(film.averageRating ?? 0))" + (film.visits > 1 ? " · seen \(film.visits) times" : "")
    }

    private static func watched(_ film: WrappedFilm, _ circle: Bool, _ format: Format) -> String {
        circle ? "\(format.count(film.viewers, "person", "people")) · \(format.count(film.visits, "visit", "visits"))"
            : "Seen \(film.visits) times"
    }

    private static func moment(_ label: String, _ moment: WrappedMoment, _ circle: Bool, _ format: Format) -> WrappedRow {
        WrappedRow(moment.movie.title, "\(label) · \(format.day(moment.seenDate))" + (circle ? " · \(moment.displayName)" : ""),
                   movie: moment.movie)
    }

    private static func person(_ identityId: String, _ displayName: String, _ me: String?) -> String {
        me != nil && identityId == me ? "You" : displayName
    }

    private struct Format {
        let locale: Locale
        let timeZone: TimeZone

        func number(_ value: Int) -> String {
            let formatter = NumberFormatter()
            formatter.locale = locale
            formatter.numberStyle = .decimal
            return formatter.string(from: NSNumber(value: value)) ?? String(value)
        }

        func count(_ value: Int, _ one: String, _ many: String) -> String {
            "\(number(value)) \(value == 1 ? one : many)"
        }

        func stars(_ value: Double) -> String {
            let formatter = NumberFormatter()
            formatter.locale = locale
            formatter.minimumFractionDigits = 0
            formatter.maximumFractionDigits = 1
            let rounded = (value * 10).rounded(.toNearestOrAwayFromZero) / 10
            return formatter.string(from: NSNumber(value: rounded)) ?? String(rounded)
        }

        func monthName(_ index: Int) -> String {
            let formatter = DateFormatter()
            formatter.locale = locale
            return formatter.standaloneMonthSymbols[index]
        }

        func day(_ date: Date) -> String {
            let formatter = DateFormatter()
            formatter.locale = locale
            formatter.timeZone = timeZone
            formatter.setLocalizedDateFormatFromTemplate("MMMd")
            return formatter.string(from: date)
        }
    }
}
