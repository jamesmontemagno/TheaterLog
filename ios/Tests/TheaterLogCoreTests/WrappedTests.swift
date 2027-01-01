import Foundation
import Testing
@testable import TheaterLogCore

@Suite("Wrapped year in review")
struct WrappedTests {
    private let eastern = TimeZone(secondsFromGMT: -5 * 3600)!
    private let english = Locale(identifier: "en_US")

    private func date(_ text: String) -> Date { ISO8601DateFormatter().date(from: text)! }

    @Test func decodesTheBackendCircleContractAndNamesYou() throws {
        let wrapped = try Wire.decoder().decode(Wrapped.self, from: Data("""
        {"year":2026,"visits":3,"films":2,"months":[0,0,2,0,0,0,0,0,0,0,0,1],"cinemaVisits":2,"homeVisits":1,
        "cinemas":[{"name":"Moonbeam Picture House","count":2}],"homeWays":[{"name":"Netflix","count":1}],"ratedVisits":3,
        "averageRating":4.5,"topRated":[{"movie":{"id":7,"title":"Film","overview":"","releaseDate":null,"posterPath":null,
        "backdropPath":null,"runtime":null,"genres":null},"visits":2,"viewers":2,"ratings":2,"averageRating":4.75}],
        "mostWatched":[{"movie":{"id":7,"title":"Film","overview":"","releaseDate":null,"posterPath":null,"backdropPath":null,
        "runtime":null,"genres":null},"visits":2,"viewers":2,"ratings":2,"averageRating":4.75}],
        "reactions":[{"name":"amazing","count":2},{"name":"liked","count":1}],"reviews":1,
        "first":{"movie":{"id":7,"title":"Film","overview":"","releaseDate":null,"posterPath":null,"backdropPath":null,
        "runtime":null,"genres":null},"seenDate":"2026-03-01T20:00:00+00:00","displayName":"Jo"},"latest":null,
        "members":[{"identityId":"jo","displayName":"Jo","visits":2,"films":2,"averageRating":4.5,"favorite":null},
        {"identityId":"me","displayName":"Al","visits":1,"films":1,"averageRating":4.5,"favorite":null}],
        "minutes":null,"genres":null,"emojiReactions":4,"replies":2,
        "mostTalkedAbout":{"id":"v1","identityId":"me","displayName":"Al","movie":{"id":7,"title":"Film","overview":"",
        "releaseDate":null,"posterPath":null,"backdropPath":null},"seenDate":"2026-03-01T20:00:00+00:00","ratingHalfStars":9,
        "reaction":"amazing","review":null,"location":null,"updatedAt":"2026-03-02T20:00:00.1234567+00:00",
        "reactions":[{"identityId":"jo","displayName":"Jo","kind":"heart"}],
        "comments":[{"id":"c1","identityId":"jo","displayName":"Jo","text":"Yes!","createdAt":"2026-03-02T20:00:00+00:00"}]}}
        """.utf8))

        let slides = WrappedPresentation.slides(wrapped, kind: .circle, timeZone: .gmt, circleName: "Friends", me: "me",
                                                locale: english)

        #expect(slides.map(\.id) == ["intro", "months", "places", "topRated", "mostWatched", "members", "feelings",
                                     "chatter", "moments", "outro"])
        #expect(slides[0].headline == "3 shared visits")
        #expect(slides[0].caption == "2 films · 2 people logged")
        #expect(slides[1].headline == "March")
        #expect(slides[3].caption == "★ 4.8 average · 2 ratings")
        #expect(slides[5].rows.map(\.title) == ["Jo", "You"])
        #expect(slides[7].rows.first?.detail == "Your visit · 1 reaction · 1 reply")
        #expect(slides[9].caption == "Thanks for sharing the big screen with Friends.")
    }

    @Test func diaryUsesTheLocalYearCountsSharedCopiesOnceAndBuildsDiaryCards() {
        let film = Movie(id: 1, title: "Film", runtime: 120, genres: ["Drama"])
        let second = Movie(id: 2, title: "Second", runtime: 95, genres: ["Comedy", "drama"])
        let entries = [
            Viewing(id: "a", movieId: 1, seenDate: date("2026-03-01T20:00:00Z"), ratingHalfStars: 10, reaction: .amazing,
                    review: "Loved it", location: "Moonbeam Picture House", shareSetId: "set"),
            // The same log shared with a second circle.
            Viewing(id: "b", movieId: 1, seenDate: date("2026-03-01T20:00:00Z"), ratingHalfStars: 10, reaction: .amazing,
                    review: "Loved it", location: "Moonbeam Picture House", shareSetId: "set"),
            // December 31 at 10 PM locally is already January 1 in UTC: it still belongs to 2026.
            Viewing(id: "c", movieId: 1, seenDate: date("2027-01-01T03:00:00Z"), ratingHalfStars: 8, reaction: .liked,
                    location: "At home · Streaming"),
            Viewing(id: "d", movieId: 2, seenDate: date("2026-03-09T20:00:00Z"), reaction: .liked, location: "Cinema"),
            Viewing(id: "e", movieId: 2, seenDate: date("2027-01-01T06:00:00Z")),
            Viewing(id: "f", movieId: 2, seenDate: date("2026-05-01T20:00:00Z"), deleted: true)
        ]

        let wrapped = WrappedPresentation.diary(entries, movies: [1: film, 2: second], year: 2026, timeZone: eastern)

        #expect(wrapped.visits == 3)
        #expect(wrapped.films == 2)
        #expect(wrapped.months[2] == 2 && wrapped.months[11] == 1)
        #expect(wrapped.minutes == 335)
        #expect(wrapped.genres == [WrappedTally(name: "Drama", count: 3), WrappedTally(name: "Comedy", count: 1)])
        #expect(wrapped.cinemaVisits == 2 && wrapped.homeVisits == 1)
        #expect(wrapped.cinemas == [WrappedTally(name: "Moonbeam Picture House", count: 1)])
        #expect(wrapped.homeWays == [WrappedTally(name: "Streaming", count: 1)])
        #expect(wrapped.topRated.map(\.averageRating) == [5])
        #expect(wrapped.mostWatched.map(\.movie.id) == [1])
        #expect(wrapped.reactions == [WrappedTally(name: "liked", count: 2), WrappedTally(name: "amazing", count: 1)])
        #expect(wrapped.members.isEmpty)

        let slides = WrappedPresentation.slides(wrapped, kind: .diary, timeZone: eastern, locale: english)
        #expect(slides.map(\.id) == ["intro", "months", "places", "topRated", "mostWatched", "genres", "feelings",
                                     "moments", "outro"])
        #expect(slides[0].headline == "3 visits")
        #expect(slides[0].caption == "2 films · about 5 hours")
        #expect(slides[2].headline == "67% at the cinema")
        #expect(slides[2].accessibilityText.contains("Streaming, 1 visit at home"))
        #expect(slides[3].caption == "★ 5 · seen 2 times")
        #expect(slides[6].headline == "😊 Liked")
        #expect(slides[7].rows.last?.detail == "Latest · Dec 31")
    }

    @Test func seasonYearsAndOffsetsLookBackInJanuary() {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = eastern
        let january = date("2027-01-15T17:00:00Z")
        #expect(WrappedPresentation.inSeason(january, calendar: calendar))
        #expect(!WrappedPresentation.inSeason(date("2026-11-30T17:00:00Z"), calendar: calendar))
        #expect(WrappedPresentation.defaultYear(january, calendar: calendar) == 2026)
        #expect(WrappedPresentation.defaultYear(date("2027-12-01T17:00:00Z"), calendar: calendar) == 2027)
        #expect(WrappedPresentation.defaultYear(date("2028-01-15T17:00:00Z"), calendar: calendar) == 2027)
        #expect(WrappedPresentation.circleYearChoices(date("2027-12-01T17:00:00Z"), calendar: calendar) == [2027, 2026])
        #expect(WrappedPresentation.circleYearChoices(date("2028-01-15T17:00:00Z"), calendar: calendar) == [2027, 2026])
        #expect(WrappedPresentation.offsetMinutes(year: 2026, timeZone: eastern) == -300)
        let old = [Viewing(movieId: 1, seenDate: date("2024-06-01T12:00:00Z"))]
        #expect(WrappedPresentation.diaryYears(old, timeZone: eastern, now: january) == [2026])
        #expect(WrappedPresentation.diaryStartYear(old, timeZone: eastern, now: january) == 2026)
        let empty = WrappedPresentation.diary([], movies: [:], year: 2026, timeZone: eastern)
        #expect(WrappedPresentation.slides(empty, kind: .diary, timeZone: eastern, locale: english).map(\.id) == ["empty"])
    }

    @Test func demoCircleSummarizesLoadedVisitsWithoutDiaryOnlyStats() {
        let now = date("2026-07-01T12:00:00Z")
        let feed = DemoCatalog.friendFeed(now: now)
        let year = Calendar(identifier: .gregorian).component(.year, from: now)

        let wrapped = WrappedPresentation.circle(feed: feed, group: DemoCatalog.group, year: year, timeZone: .gmt)

        #expect(wrapped.visits > 0)
        #expect(wrapped.months.reduce(0, +) == wrapped.visits)
        #expect(wrapped.members.map(\.visits).reduce(0, +) == wrapped.visits)
        #expect(wrapped.genres == nil && wrapped.minutes == nil)
        let slides = WrappedPresentation.slides(wrapped, kind: .circle, timeZone: .gmt, circleName: DemoCatalog.group.name,
                                                me: DemoCatalog.identityId, locale: english)
        #expect(slides.first?.id == "intro" && slides.last?.id == "outro")
        #expect(!slides.contains { $0.id == "genres" })
    }
}
