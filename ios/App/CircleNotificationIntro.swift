import SwiftUI
import TheaterLogCore

struct CircleNotificationIntro: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @Environment(\.dismiss) private var dismiss
    @State private var logs = false
    @State private var wishlist = false
    @State private var replies = false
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
        return "Choose what you'd like to hear about from your circle."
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
                        if alertsSelected {
                            alertSummary("Movie logs", enabled: model.currentPushPreferences?.logs == true)
                            alertSummary("Wishlist additions", enabled: model.currentPushPreferences?.wishlist == true)
                            alertSummary("Replies", enabled: model.currentPushPreferences?.replies == true)
                        } else {
                            Toggle("Movie logs", isOn: $logs).frame(minHeight: 44)
                            Toggle("Wishlist additions", isOn: $wishlist).frame(minHeight: 44)
                            Toggle("Replies", isOn: $replies).frame(minHeight: 44)
                        }
                    }
                    .disabled(enabling)
                }

                VStack(alignment: .leading, spacing: 8) {
                    Label("Private on your lock screen", systemImage: "lock")
                        .font(.headline)
                    Text("Alerts use generic text. They don't include movie names, reviews, or people's names.")
                        .foregroundStyle(.secondary)
                    Text("Change what you receive anytime in Settings.")
                        .foregroundStyle(.secondary)
                }
                .padding(16)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(theme.surface, in: .rect(cornerRadius: theme.radius(16)))

                if enabling {
                    ProgressView("Updating this device...")
                } else if sameCircle && (attempted || alertsSelected) {
                    Text(model.pushStatus).font(.footnote).foregroundStyle(.secondary)
                        .accessibilityAddTraits(.updatesFrequently)
                }

                VStack(spacing: 8) {
                    if sameCircle && !alertsSelected {
                        Button("Enable selected alerts", action: enable).theaterPrimaryButton(theme: theme)
                            .frame(minHeight: 44)
                            .disabled(enabling || model.isPushBusy || !(logs || wishlist || replies))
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

    private func alertSummary(_ title: String, enabled: Bool) -> some View {
        LabeledContent(title, value: enabled ? "On" : "Off")
            .frame(minHeight: 44)
    }

    private func enable() {
        enabling = true
        attempted = true
        Task {
            if sameCircle {
                await model.setCircleNotifications(logs: logs, wishlist: wishlist, replies: replies)
            }
            enabling = false
        }
    }
}
