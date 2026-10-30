import SwiftUI
import TheaterLogCore

extension Color {
    static let cinemaBlack = Color(red: 0.035, green: 0.04, blue: 0.06)
    static let cinemaGold = Color(red: 1, green: 0.76, blue: 0.36)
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
    let movie: Movie
    var backdrop = false
    @State private var image: UIImage?
    var body: some View {
        GeometryReader { geometry in
            ZStack {
                LinearGradient(colors: [.indigo.opacity(0.5), .cinemaBlack], startPoint: .topLeading, endPoint: .bottomTrailing)
                if let image {
                    Image(uiImage: image).resizable().scaledToFill()
                } else {
                    Image(systemName: "film.stack").font(.largeTitle).foregroundStyle(.white.opacity(0.35))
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
    let movie: Movie
    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            MovieArtwork(movie: movie)
                .aspectRatio(2.0 / 3.0, contentMode: .fit)
                .clipShape(.rect(cornerRadius: 16))
                .overlay(RoundedRectangle(cornerRadius: 16).stroke(.white.opacity(0.08)))
            Text(movie.title).font(.subheadline.weight(.semibold))
                .lineLimit(dynamicTypeSize.isAccessibilitySize ? nil : 2)
            Text(movie.year).font(.caption).foregroundStyle(.secondary)
        }
        .foregroundStyle(.primary)
        .accessibilityElement(children: .combine)
    }
}

struct StatusStrip: View {
    let text: String
    let icon: String
    var body: some View {
        Label(text, systemImage: icon)
            .font(.caption).foregroundStyle(Color.cinemaGold)
            .frame(maxWidth: .infinity).padding(8)
            .background(.ultraThinMaterial)
    }
}

struct RatingLabel: View {
    let halfStars: Int?
    var body: some View {
        if let stars = DiaryMath.stars(halfStars) {
            Label(stars.formatted(.number.precision(.fractionLength(1))), systemImage: "star.fill")
                .font(.subheadline.weight(.semibold)).foregroundStyle(Color.cinemaGold)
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
    let item: FeedItem
    var allowsReviewExpansion = false
    @State private var isReviewExpanded = false
    @State private var reviewHeights: [ReviewMeasurementKey: CGFloat] = [:]
    private var reviewIsTruncated: Bool {
        guard let collapsed = reviewHeights[ReviewMeasurementKey(itemID: item.id, height: .collapsed)],
              let full = reviewHeights[ReviewMeasurementKey(itemID: item.id, height: .full)] else { return false }
        return full > collapsed + 1
    }
    var body: some View {
        HStack(alignment: .top, spacing: 16) {
            MovieArtwork(movie: item.movie)
                .frame(width: 94, height: 141).clipShape(.rect(cornerRadius: 12))
            VStack(alignment: .leading, spacing: 8) {
                Text(item.displayName).font(.caption.weight(.bold)).foregroundStyle(Color.cinemaGold)
                Text(item.movie.title).font(.headline)
                HStack {
                    if let reaction = item.reaction { Text("\(reaction.symbol) \(reaction.title)").font(.subheadline) }
                    RatingLabel(halfStars: item.ratingHalfStars)
                }
                if let review = item.review, !review.isEmpty {
                    Text(review).font(.subheadline).foregroundStyle(.secondary)
                        .lineLimit(allowsReviewExpansion && isReviewExpanded ? nil : 3)
                        .background {
                            if allowsReviewExpansion {
                                Text(review).font(.subheadline).lineLimit(3)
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
                                Text(review).font(.subheadline).fixedSize(horizontal: false, vertical: true)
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
                    if allowsReviewExpansion && (reviewIsTruncated || isReviewExpanded) {
                        Button(isReviewExpanded ? "Show less" : "Read full review") {
                            isReviewExpanded.toggle()
                        }
                        .font(.caption.weight(.semibold))
                        .accessibilityIdentifier("expand-review-\(item.id)")
                    }
                }
                Text(item.seenDate, format: .dateTime.month(.abbreviated).day().year())
                    .font(.caption).foregroundStyle(.tertiary)
                if let location = item.location {
                    Label(location, systemImage: "mappin").font(.caption).foregroundStyle(.secondary)
                }
            }
            Spacer(minLength: 0)
        }
        .onPreferenceChange(ReviewTextHeightsPreferenceKey.self) { reviewHeights = $0 }
        .padding(16)
        .background(.white.opacity(0.045), in: .rect(cornerRadius: 22))
        .foregroundStyle(.primary)
    }
}

struct TMDBAttribution: View {
    var body: some View {
        VStack(spacing: 6) {
            Text("Movie metadata & artwork by TMDB").font(.caption.weight(.semibold))
            Text("This product uses the TMDB API but is not endorsed or certified by TMDB.")
                .font(.caption2).multilineTextAlignment(.center)
            Link("Visit The Movie Database", destination: URL(string: "https://www.themoviedb.org")!)
                .font(.caption)
        }
        .foregroundStyle(.secondary).frame(maxWidth: .infinity).padding()
    }
}
