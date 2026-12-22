import SwiftUI
import TheaterLogCore
import UIKit

struct SettingsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @AppStorage(AppTheme.preferenceKey, store: AppTheme.preferences) private var themeName = AppTheme.automatic.rawValue
    @State private var recover = false
    @State private var savedRecoveryCode: AppModel.RecoveryCode?
    @State private var recoveryCodeError: String?
    @State private var deletingIdentity: String?
    var body: some View {
        List {
                Section {
                    NavigationLink {
                        ManageCirclesView()
                    } label: {
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Manage Circles")
                            Text("\(model.group.map(model.directory.name) ?? "No active circle") · \(model.groups.count) of 5 circles")
                                .font(.subheadline).foregroundStyle(.secondary)
                        }.frame(minHeight: 44)
                    }.accessibilityIdentifier("manageCircles")
                }
                Section("Appearance") {
                    ForEach(AppTheme.allCases, id: \.self) { option in
                        Button {
                            themeName = option.rawValue
                        } label: {
                            HStack {
                                VStack(alignment: .leading, spacing: 4) {
                                    Text(option.name).foregroundStyle(.primary)
                                    Text(option.tagline).font(.caption).foregroundStyle(.secondary)
                                }
                                Spacer()
                                if theme == option {
                                    Image(systemName: "checkmark").foregroundStyle(theme.accent)
                                }
                            }
                            .frame(minHeight: 44)
                            .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                        .accessibilityElement(children: .combine)
                        .accessibilityValue(theme == option ? "Selected" : "Not selected")
                        .accessibilityIdentifier("appearance-\(option.rawValue)")
                    }
                }
                if model.isDemo {
                    Section("Demo mode") {
                        Text("Explore sample movies and friends. Logs and edits stay in memory and reset when the app restarts. No backend or Keychain access is used.")
                        Button("Reset demo data") { model.resetDemo() }
                    }
                }
                Section("Sync & identity") {
                    LabeledContent("Pending changes", value: String(model.pendingCount))
                    if !model.conflicts.isEmpty {
                        NavigationLink("Resolve conflicting changes") { ConflictView() }
                    }
                    Button(model.isSyncing ? "Syncing…" : "Sync now", systemImage: "arrow.clockwise") {
                        Task { await model.sync() }
                    }.disabled(model.isSyncing || !model.isAuthenticated || model.isDemo)
                    ShareLink("Export local diary", item: model.diaryExport)
                    if model.hasIdentity && !model.isDemo {
                        Button("Show recovery code", systemImage: "key") {
                            do {
                                if let recovery = try model.savedRecoveryCode() {
                                    savedRecoveryCode = recovery
                                } else {
                                    recoveryCodeError = "No current recovery code is saved on this device. Check the password manager or backup where you saved it."
                                }
                            } catch { recoveryCodeError = error.localizedDescription }
                        }
                        .accessibilityIdentifier("showRecoveryCode")
                    }
                    Button("Recover or switch identity") { recover = true }.disabled(model.isDemo)
                    if !model.ownedGroups.isEmpty {
                        Text("Before deleting your identity, transfer ownership or delete: \(model.ownedGroups.map(model.directory.name).joined(separator: ", ")).")
                            .font(.footnote).foregroundStyle(.secondary)
                    }
                    Button("Delete identity and diary", role: .destructive) { deletingIdentity = model.identityId }
                        .disabled(!model.isAuthenticated || model.isDemo || !model.ownedGroups.isEmpty)
                }
                Section("Your privacy") {
                    if model.isDemo {
                        Text("Demo mode uses fictional activity and an isolated in-memory diary. Your real diary and credentials are not read or changed. Search only covers the sample catalog; account and group administration are disabled.")
                    } else {
                        Text("Your credential and any recovery code saved by this app are stored only in this device’s Keychain. Keep a separate copy of the code in a password manager so you can recover on another device.")
                        Text("Private diary entries, group activity, and movie metadata are cached on this device for offline use. Leaving, removal, or deletion clears group data when a device reconnects; it cannot retract screenshots, exports, or copies on offline devices.")
                        Text("Sync runs while the app is active and when connectivity returns. Background delivery is not guaranteed. Pending changes remain on this device until the server confirms them.")
                        Text("Recovery replaces local diary data, including unsynced entries. Personal wishlists stay private and are kept separately for each identity on this device. A revoked credential does not erase your unsynced diary: export it before recovering.")
                    }
                }.font(.footnote).foregroundStyle(.secondary)
                Section { TMDBAttribution() }.listRowBackground(Color.clear)
            }
            .scrollContentBackground(theme.isRetro ? .hidden : .automatic)
            .theaterFormBackground(theme: theme)
            .navigationTitle("Settings")
            .task { await model.refreshPushRegistration() }
            .disabled(model.isBusy)
            .sheet(isPresented: $recover) { RecoverIdentityView() }
            .sheet(isPresented: Binding(get: { savedRecoveryCode != nil }, set: { if !$0 { savedRecoveryCode = nil } })) {
                if let savedRecoveryCode {
                    RecoveryCodeView(recovery: savedRecoveryCode, requiresAcknowledgement: false)
                        .theaterContentColors(theme: theme)
                }
            }
            .onChange(of: model.identityId) { _, _ in savedRecoveryCode = nil }
            .onChange(of: model.isAuthenticated) { _, authenticated in
                if !authenticated { savedRecoveryCode = nil }
            }
            .alert("Recovery code unavailable", isPresented: Binding(get: { recoveryCodeError != nil },
                set: { if !$0 { recoveryCodeError = nil } })) {
                Button("OK") { recoveryCodeError = nil }
            } message: { Text(recoveryCodeError ?? "") }
            .confirmationDialog("Delete my identity?", isPresented: Binding(get: { deletingIdentity != nil },
                set: { if !$0 { deletingIdentity = nil } }), titleVisibility: .visible, presenting: deletingIdentity) { identity in
                Button("Delete my identity", role: .destructive) {
                    Task { if model.identityId == identity { await model.deleteIdentity() } }
                }
            } message: { _ in
                Text("Permanently delete your server identity and diary, leave all circles and erase this identity’s local data, including \(model.pendingCount) pending changes. This cannot be undone.")
            }
    }
}

struct ManageCirclesView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @State private var setup = false

    var body: some View {
        List {
            Section {
                ForEach(model.groups) { circle in
                    let active = model.group?.key == circle.key
                    NavigationLink {
                        CircleDetailsView(key: circle.key)
                    } label: {
                        HStack {
                            VStack(alignment: .leading, spacing: 4) {
                                Text(model.directory.name(for: circle))
                                Text("\(circle.ownerId == model.identityId ? "Owner" : "Member") · \(circle.members.count) \(circle.members.count == 1 ? "person" : "people")")
                                    .font(.subheadline).foregroundStyle(.secondary)
                            }
                            Spacer()
                            if active { Image(systemName: "checkmark").foregroundStyle(theme.accent) }
                        }.frame(minHeight: 44)
                    }
                    .accessibilityValue(active ? "Active" : "Inactive")
                    .accessibilityIdentifier("circleDetails-\(circle.id)")
                }
                Button("Create or join a circle", systemImage: "plus") { setup = true }
                    .disabled(!model.directory.canAdd || !model.isAuthenticated || model.isDemo || model.isBusy)
                    .accessibilityIdentifier("addCircle")
            } header: {
                Text("\(model.groups.count) of 5 circles")
            } footer: {
                if model.groups.count == CircleDirectory.limit {
                    Text("You can own or join up to five circles in total. Leave or delete a circle to add another.")
                } else if !model.directory.canAdd {
                    Text("This server supports one circle. Update the server to add another.")
                } else {
                    Text("The active circle is where new shares go on this device. Switching never moves existing shares.")
                }
            }
            if !model.isOnline {
                Label("Offline · showing saved circles", systemImage: "wifi.slash")
            } else if model.isSyncing {
                LoadingStatus("Updating circles…", systemImage: "person.3")
            }
        }
        .refreshable { await model.sync() }
        .scrollContentBackground(theme.isRetro ? .hidden : .automatic)
        .theaterFormBackground(theme: theme)
        .navigationTitle("Manage Circles")
        .sheet(isPresented: $setup) { GroupSetupView() }
    }
}

private struct CircleDetailsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @Environment(\.dismiss) private var dismiss
    let key: CircleKey
    @State private var action: Action?
    @State private var copiedInvite: (code: String, id: UUID)?
    @State private var renaming: TheaterLogCore.Group?
    @State private var newName = ""
    private var circle: TheaterLogCore.Group? { model.groups.first { $0.key == key } }

    private struct Action {
        let circle: TheaterLogCore.Group
        let title: String
        let explanation: String
        let perform: @MainActor () async -> Void
    }

    var body: some View {
        List {
            if let group = circle {
                let owner = group.ownerId == model.identityId
                let name = model.directory.name(for: group)
                Section {
                        LabeledContent("Name", value: group.name)
                        LabeledContent("People", value: String(group.members.count))
                        LabeledContent("Your role", value: owner ? "Owner" : "Member")
                        if let me = group.members.first(where: { $0.id == model.identityId }) {
                            LabeledContent("Your display name", value: me.displayName)
                        }
                        if model.group?.key == key {
                            Label("Active on this device", systemImage: "checkmark")
                        } else {
                            Button("Make Active") { model.selectCircle(group) }
                                .accessibilityIdentifier("makeCircleActive")
                            Text("New shares will go to \(name). Existing shares won’t move.")
                                .font(.footnote).foregroundStyle(.secondary)
                        }
                }
                if owner {
                    Section("Circle settings") {
                            Button("Rename circle") { newName = group.name; renaming = group }
                                .accessibilityIdentifier("renameCircle")
                            if let code = group.joinCode {
                                VStack(alignment: .leading, spacing: 4) {
                                    Text("Invite code")
                                    HStack {
                                        Text(code).font(.system(.body, design: .monospaced))
                                            .textSelection(.enabled).privacySensitive()
                                            .frame(maxWidth: .infinity, alignment: .leading)
                                        Button {
                                            UIPasteboard.general.string = code
                                            copiedInvite = (code, UUID())
                                        } label: {
                                            Image(systemName: "doc.on.doc").frame(minWidth: 44, minHeight: 44)
                                        }
                                        .buttonStyle(.borderless)
                                        .accessibilityLabel("Copy invite code")
                                        .accessibilityIdentifier("copyInviteCode")
                                    }
                                    if copiedInvite?.code == code {
                                        Text("Invite code copied")
                                            .font(.footnote).foregroundStyle(.secondary)
                                            .accessibilityIdentifier("inviteCodeCopied")
                                    }
                                }
                                if let link = CircleInviteLink.url(for: code) {
                                    ShareLink("Share invite link", item: link)
                                }
                            } else { Text("Invites are disabled").foregroundStyle(.secondary) }
                            Button("Rotate invite code") { Task { await model.rotateInvite(enabled: true, in: group) } }
                            Button("Disable invites") { Task { await model.rotateInvite(enabled: false, in: group) } }
                                .disabled(group.joinCode == nil)
                    }.disabled(model.isDemo)
                }
                Section("Circle notifications") {
                    Toggle("New movie logs", isOn: consent(\.logs, in: group))
                        .accessibilityIdentifier("circleLogNotifications")
                    Toggle("Wishlist additions", isOn: consent(\.wishlist, in: group))
                        .accessibilityIdentifier("circleWishlistNotifications")
                    Toggle("New replies", isOn: consent(\.replies, in: group))
                        .accessibilityIdentifier("circleReplyNotifications")
                    Toggle("Reactions to your logs", isOn: consent(\.reactions, in: group))
                        .accessibilityIdentifier("circleReactionNotifications")
                    Text(model.pushStatus(for: group)).font(.footnote).foregroundStyle(.secondary)
                    Text("Alerts are for this device and circle only and exclude your own activity. Names and movie titles can appear on your lock screen. Reviews and reply text stay in the app.")
                        .font(.footnote).foregroundStyle(.secondary)
                    Button("Retry notification setup") {
                        Task {
                            do { try model.loadPushSettings() } catch { model.pushError = error.localizedDescription; return }
                            if let preferences = model.preferences(for: group), preferences.hasEnabledAlerts {
                                await model.setCircleNotifications(logs: preferences.logs, wishlist: preferences.wishlist,
                                    replies: preferences.replies, reactions: preferences.reactions, in: group)
                            } else { await model.refreshPushRegistration() }
                        }
                    }
                    Button("Open iOS notification settings") { UIApplication.shared.open(URL(string: UIApplication.openSettingsURLString)!) }
                }.disabled(!model.canUsePush || !model.isAuthenticated || model.isPushBusy)
                    Section("Members") {
                        ForEach(group.members) { member in
                            HStack {
                                VStack(alignment: .leading) {
                                    Text(member.displayName)
                                    if member.id == group.ownerId { Text("Owner").font(.caption).foregroundStyle(theme.accent) }
                                }
                                Spacer()
                                if member.id == model.identityId {
                                    Text("You").foregroundStyle(.secondary)
                                } else if owner {
                                    Menu {
                                        Button("Transfer ownership") {
                                            action = Action(circle: group, title: "Make \(member.displayName) owner of \(name)",
                                                explanation: "You’ll become a member. The new owner controls invites, membership and deletion.") {
                                                    await model.transfer(to: member.id, in: group)
                                                }
                                        }
                                        Button("Remove member", role: .destructive) {
                                            action = Action(circle: group, title: "Remove \(member.displayName) from \(name)",
                                                explanation: "Their shares will be removed. Their private diary won’t change.") {
                                                    await model.removeMember(member, from: group)
                                                }
                                        }
                                    } label: { Image(systemName: "ellipsis.circle").frame(minWidth: 44, minHeight: 44) }
                                        .accessibilityLabel("Manage \(member.displayName)")
                                }
                            }
                        }
                    }.disabled(model.isDemo)
                Section {
                    Button("Withdraw all my shares", role: .destructive) {
                        action = Action(circle: group, title: "Withdraw all my shares from \(name)",
                            explanation: "Pending wishlist shares will be discarded. Pending visit shares need your decision. Your diary and personal wishlist stay private.") {
                                await model.withdrawShares(in: group)
                            }
                    }
                    Button(owner ? "Delete circle" : "Leave circle", role: .destructive) {
                        action = Action(circle: group, title: owner ? "Delete \(name)" : "Leave \(name)",
                            explanation: owner
                                ? "Permanently delete this circle, feed and shared wishlist for everyone. Personal diaries and wishlists won’t change."
                                : "Your shares will be removed from this circle. Your private diary and personal wishlist won’t change.") {
                                    await model.leaveGroup(delete: owner, target: group)
                                }
                    }
                }.disabled(model.isDemo)
            }
        }
            .scrollContentBackground(theme.isRetro ? .hidden : .automatic)
            .theaterFormBackground(theme: theme)
            .navigationTitle(circle?.name ?? "Circle")
            .navigationBarTitleDisplayMode(.inline)
            .task { await model.refreshPushRegistration() }
            .disabled(model.isBusy)
            .onChange(of: circle) {
                copiedInvite = nil
                if circle == nil { dismiss() }
            }
            .task(id: copiedInvite?.id) {
                guard copiedInvite != nil else { return }
                try? await Task.sleep(for: .seconds(3))
                if !Task.isCancelled { copiedInvite = nil }
            }
            .confirmationDialog(action?.title ?? "", isPresented: Binding(get: { action != nil }, set: { if !$0 { action = nil } }),
                                titleVisibility: .visible, presenting: action) { selected in
                Button(selected.title, role: .destructive) {
                    Task { await selected.perform() }
                }
                .disabled(selected.circle != circle)
            } message: { Text($0.explanation) }
            .alert("Rename \(renaming?.name ?? "circle")", isPresented: Binding(get: { renaming != nil },
                set: { if !$0 { renaming = nil } }), presenting: renaming) { target in
                TextField("Circle name", text: $newName)
                Button("Cancel", role: .cancel) {}
                Button("Rename") {
                    let name = newName.trimmed
                    Task { await model.renameGroup(to: name, in: target) }
                }
                .disabled(newName.trimmed.isEmpty || newName.trimmed.utf16.count > 80 || newName.trimmed == target.name)
            } message: { _ in Text("Everyone in the circle will see the new name.") }
    }

    private func consent(_ kind: WritableKeyPath<PushPreferences, Bool>, in group: TheaterLogCore.Group) -> Binding<Bool> {
        Binding(get: { model.preferences(for: group)?[keyPath: kind] ?? false }, set: { value in
            guard let identity = model.identityId, let fingerprint = model.pushCredentialFingerprint else { return }
            var updated = model.preferences(for: group) ?? PushPreferences(identityId: identity, groupId: group.id,
                membershipId: group.membershipId, credentialFingerprint: fingerprint)
            updated[keyPath: kind] = value
            Task {
                await model.setCircleNotifications(logs: updated.logs, wishlist: updated.wishlist, replies: updated.replies,
                                                   reactions: updated.reactions, in: group)
            }
        })
    }
}
