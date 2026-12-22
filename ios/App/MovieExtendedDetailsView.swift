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
        VStack(alignment: .leading, spacing: 12) {
            Button { expanded.toggle() } label: {
                HStack(spacing: 8) {
                    Image(systemName: "chevron.right").font(.subheadline.bold())
                        .rotationEffect(.degrees(expanded ? 90 : 0))
                    Text("More details").font(.headline)
                    Spacer(minLength: 0)
                }
                .frame(maxWidth: .infinity, minHeight: 44, alignment: .leading)
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityValue(expanded ? Text("Expanded") : Text("Collapsed"))
            .accessibilityIdentifier("extendedDetailsDisclosure")
            // Extended TMDB data is only requested after the user explicitly expands this section.
            if expanded { content }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .onChange(of: expanded) { _, open in
            if open { Task { await load() } }
        }
        .onDisappear { requestID = UUID(); loading = false; expanded = false }
    }

    private var content: some View {
        VStack(alignment: .leading, spacing: 10) {
            if let details = cached?.details {
                if let tagline = details.tagline {
                    Text(tagline).italic().foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                }
                field("Original title", details.originalTitle)
                field("Original language", details.originalLanguage.map {
                    Locale.current.localizedString(forLanguageCode: $0) ?? $0
                })
                field("US certification", details.usCertification)
                if !details.directors.isEmpty { field("Directed by", details.directors.joined(separator: ", ")) }
                if !details.cast.isEmpty {
                    Text("Cast").font(.subheadline.bold()).padding(.top, 4).accessibilityAddTraits(.isHeader)
                    ForEach(Array(details.cast.enumerated()), id: \.offset) { _, member in
                        MovieDetailRow(title: member.name, value: member.character ?? "", localize: false)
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
            if loading {
                LoadingStatus(cached?.details == nil ? "Loading details…" : "Updating saved details…",
                              systemImage: "film")
            }
            if let message {
                Text(message).font(.footnote).foregroundStyle(.secondary)
                    .accessibilityIdentifier("extendedDetailsError")
                Button("Retry loading details") { Task { await load() } }
                    .disabled(loading).accessibilityIdentifier("retryExtendedDetails")
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .accessibilityIdentifier("extendedDetailsContent")
    }

    @ViewBuilder private func field(_ label: String, _ value: String?) -> some View {
        if let value, !value.isEmpty { MovieDetailRow(title: label, value: value) }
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

/// White label on the left and secondary value on the right; long values wrap instead of truncating.
struct MovieDetailRow: View {
    let title: String
    let value: String
    var identifier: String? = nil
    var localize = true

    var body: some View {
        let label = localize ? NSLocalizedString(title, comment: "Movie detail field label") : title
        HStack(alignment: .firstTextBaseline, spacing: 16) {
            Text(label).foregroundStyle(.primary)
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: 150, alignment: .leading)
                .accessibilityHidden(true)
            Text(value).foregroundStyle(.secondary)
                .multilineTextAlignment(.trailing)
                .fixedSize(horizontal: false, vertical: true)
                .frame(maxWidth: .infinity, alignment: .trailing)
                .accessibilityHidden(true)
        }
        .font(.subheadline)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel(Text(value.isEmpty ? label : "\(label): \(value)"))
        .accessibilityIdentifier(identifier ?? "")
    }
}