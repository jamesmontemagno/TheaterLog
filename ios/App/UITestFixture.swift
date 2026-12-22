#if DEBUG
import Foundation
import TheaterLogCore

@MainActor enum UITestFixture {
    static func seed(_ store: LocalStore) throws {
        store.state.identityId = "00000000-0000-0000-0000-000000000001"
        let movie = Movie(id: 42, title: "A Test Film", overview: "An isolated simulator test fixture.", releaseDate: "2025-01-01")
        let entry = Viewing(id: "00000000-0000-0000-0000-000000000042", movieId: movie.id,
                            seenDate: Date(timeIntervalSince1970: 1_735_776_000),
                            ratingHalfStars: 7, reaction: .liked, review: "Opening night.",
                            location: "Test Cinema", version: "fixture-version")
        let row = try LocalEntry(viewing: entry)
        row.server = try Wire.encoder().encode(entry)
        store.context.insert(row)
        try store.cache(movie)
        try store.setWishlistMovies([movie])
        try store.context.save()
    }

    static func seedCircle(_ store: LocalStore, disabled: Bool, member: Bool) throws {
        store.state.identityId = DemoCatalog.identityId
        var group = DemoCatalog.group
        group.joinCode = disabled ? nil : "ABCDEFGH"
        if member { group.ownerId = "demo-sam" }
        try store.setGroup(group)
        try store.context.save()
    }

    static func seedCircleLimit(_ store: LocalStore) throws {
        store.state.identityId = DemoCatalog.identityId
        var directory = DemoCatalog.directory
        for index in 2..<CircleDirectory.limit {
            var group = DemoCatalog.group
            group.id = "ui-test-circle-\(index)"
            group.membershipId = "ui-test-membership-\(index)"
            directory.upsert(group)
        }
        try store.setDirectory(directory)
        try store.context.save()
    }
}
#endif
