import SwiftUI
import TheaterLogCore

struct CircleNotificationIntro: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @Environment(\.dismiss) private var dismiss
    @State private var logs = false
    @State private var wishlist = false
    @State private var replies = false
    @State private var reactions = false
    @State private var enabling = false
    @State private var attempted = false
    @State private var membership: String?
    let mode: PushIntroMode

    private var sameCircle: Bool {
        model.isAuthenticated && membership != nil && model.group?.membershipId == membership
    }

    private var alertsSelected: Bool {
        mode == .alertsSelected || model.currentPushPreferences?.hasEnabledAlerts == true
    }

    private var summary: String {
        if !sameCircle { return "Manage alerts for your current circle in Settings." }
        if model.currentPushPreferences?.hasEnabledAlerts == true {
            return "You're all set. This device has circle alerts selected."
        }
        if alertsSelected { return "This device no longer has circle alerts selected." }
        return "Choose what you’d like to hear about from \(model.group.map(model.directory.name) ?? "your circle")."
    }

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 24) {
                VStack(alignment: .leading, spacing: 10) {
                    Image(systemName: "bell.badge").font(.largeTitle).foregroundStyle(theme.accent)
                        .accessibilityHidden(true)
                    Text("Stay in the circle")
                        .font(.system(.largeTitle, design: theme.isRetro ? .rounded : .serif).bold())
                        .accessibilityAddTraits(.isHeader)
                    Text(summary).foregroundStyle(.secondary)
                }

                if sameCircle {
                    VStack(alignment: .leading, spacing: 4) {
                        alertOption("Movie logs", example: "James just logged Tideglass.",
                                    selection: $logs, enabled: model.currentPushPreferences?.logs == true)
                        alertOption("Wishlist additions", example: "Alex added Past Lives to your circle wishlist.",
                                    selection: $wishlist, enabled: model.currentPushPreferences?.wishlist == true)
                        alertOption("Replies", example: "James replied to your log for Tideglass.",
                                    selection: $replies, enabled: model.currentPushPreferences?.replies == true)
                        alertOption("Reactions to your logs", example: "James reacted 🍿 to your log for Tideglass.",
                                    selection: $reactions, enabled: model.currentPushPreferences?.reactions == true)
                    }
                    .disabled(enabling)
                }

                VStack(alignment: .leading, spacing: 8) {
                    Label("Lock screen previews", systemImage: "lock")
                        .font(.headline)
                    Text("Names and movie titles can appear on your lock screen. Reviews and reply text stay in the app.")
                        .foregroundStyle(.secondary)
                    Text("Change what you receive anytime in Settings.")
                        .foregroundStyle(.secondary)
                }
                .padding(16)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(theme.surface, in: .rect(cornerRadius: theme.radius(16)))

                if enabling {
                    LoadingStatus("Updating this device…", systemImage: "bell")
                } else if sameCircle && (attempted || alertsSelected) {
                    Text(model.pushStatus).font(.footnote).foregroundStyle(.secondary)
                        .accessibilityAddTraits(.updatesFrequently)
                }

                VStack(spacing: 8) {
                    if sameCircle && !alertsSelected {
                        Button("Enable selected alerts", action: enable).theaterPrimaryButton(theme: theme)
                            .frame(minHeight: 44)
                            .disabled(enabling || model.isPushBusy || !(logs || wishlist || replies || reactions))
                    }
                    Button(alertsSelected || !sameCircle ? "Done" : "Not now") { dismiss() }
                        .buttonStyle(.glass)
                        .frame(maxWidth: .infinity, minHeight: 44)
                        .disabled(enabling)
                }
            }
            .padding(24)
            .frame(maxWidth: 480)
            .frame(maxWidth: .infinity)
        }
        .theaterBackground()
        .interactiveDismissDisabled(enabling)
        .onAppear {
            if membership == nil { membership = model.group?.membershipId }
            model.markPushIntroSeen()
        }
    }

    private func alertOption(_ title: LocalizedStringKey, example: LocalizedStringKey,
                             selection: Binding<Bool>, enabled: Bool) -> some View {
        let label = VStack(alignment: .leading, spacing: 2) {
            Text(title)
            Text(example).font(.footnote).foregroundStyle(.secondary)
        }
        return SwiftUI.Group {
            if alertsSelected {
                LabeledContent { Text(enabled ? "On" : "Off") } label: { label }
            } else {
                Toggle(isOn: selection) { label }
            }
        }
        .frame(minHeight: 44)
    }

    private func enable() {
        enabling = true
        attempted = true
        Task {
            if sameCircle {
                await model.setCircleNotifications(logs: logs, wishlist: wishlist, replies: replies, reactions: reactions)
            }
            enabling = false
        }
    }
}
