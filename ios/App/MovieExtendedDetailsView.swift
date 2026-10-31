import SwiftUI
import TheaterLogCore

struct MovieExtendedDetailsView: View {
    @Environment(AppModel.self) private var model
    let movieId: Int
    @State private var expanded = false
    @State private var cached: CachedMovieDetails?
    @State private var loading = false
    @State private var message: String?
    @State private var requestID = UUID()

    var body: some View {
        DisclosureGroup(isExpanded: $expanded) {
            VStack(alignment: .leading, spacing: 14) {
                if let details = cached?.details {
                    if let tagline = details.tagline { Text(tagline).italic() }
                    field("Original title", details.originalTitle)
                    field("Original language", details.originalLanguage.map {
                        Locale.current.localizedString(forLanguageCode: $0) ?? $0
                    })
                    field("US certification", details.usCertification)
                    if !details.directors.isEmpty { field("Directed by", details.directors.joined(separator: ", ")) }
                    if !details.cast.isEmpty {
                        Text("Cast").font(.headline).accessibilityAddTraits(.isHeader)
                        ForEach(Array(details.cast.enumerated()), id: \.offset) { _, member in
                            VStack(alignment: .leading, spacing: 2) {
                                Text(member.name).font(.subheadline.bold())
                                if let character = member.character {
                                    Text(character).font(.subheadline).foregroundStyle(.secondary)
                                }
                            }.accessibilityElement(children: .combine)
                        }
                    }
                    if let url = details.trailerURL {
                        Link(destination: url) { Label("Watch trailer on YouTube", systemImage: "play.rectangle") }
                            .accessibilityIdentifier("movieTrailer")
                    }
                    if details.tagline == nil && details.originalTitle == nil && details.originalLanguage == nil &&
                        details.usCertification == nil && details.directors.isEmpty && details.cast.isEmpty &&
                        details.trailerURL == nil {
                        Text("No additional details are available for this movie.").foregroundStyle(.secondary)
                    }
                }
                if cached?.unavailable == true {
                    Text("Additional details are unavailable.").font(.footnote).foregroundStyle(.secondary)
                }
                if loading { ProgressView(cached?.details == nil ? "Loading details..." : "Updating saved details...") }
                if let message {
                    Text(message).font(.footnote).foregroundStyle(.secondary)
                        .accessibilityIdentifier("extendedDetailsError")
                    Button("Retry loading details") { Task { await load() } }
                        .disabled(loading).accessibilityIdentifier("retryExtendedDetails")
                }
            }.padding(.top, 8).accessibilityIdentifier("extendedDetailsContent")
        } label: {
            Text("More details").accessibilityIdentifier("extendedDetailsDisclosure")
        }
        .onChange(of: expanded) { _, open in
            if open { Task { await load() } }
        }
        .onDisappear { requestID = UUID(); loading = false; expanded = false }
    }

    @ViewBuilder private func field(_ label: String, _ value: String?) -> some View {
        if let value, !value.isEmpty {
            VStack(alignment: .leading, spacing: 2) {
                Text(LocalizedStringKey(label)).font(.caption).foregroundStyle(.secondary)
                Text(value).font(.subheadline)
            }.accessibilityElement(children: .combine)
        }
    }

    @MainActor private func load() async {
        guard !loading else { return }
        let scope = model.identityId
        let token = UUID()
        requestID = token; loading = true; message = nil
        defer { if requestID == token { loading = false } }
        do {
            cached = try model.cachedDetails(movieId)
            let result = try await model.extendedDetails(movieId)
            guard requestID == token, model.identityId == scope else { return }
            cached = result
        } catch {
            guard requestID == token, model.identityId == scope, !(error is CancellationError) else { return }
            message = cached?.details == nil ? error.localizedDescription :
                "Showing saved details. \(error.localizedDescription)"
        }
    }
}
