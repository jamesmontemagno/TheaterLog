import SwiftUI
import TheaterLogCore
import UIKit

struct SettingsView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.appTheme) private var theme
    @AppStorage(AppTheme.preferenceKey, store: AppTheme.preferences) private var themeName = AppTheme.automatic.rawValue
    @State private var setup = false
    @State private var recover = false
    @State private var action: DestructiveAction?
    @State private var transferMember: Member?
    @State private var copiedInvite: (code: String, id: UUID)?
    @State private var renaming = false
    @State private var newName = ""
    private enum DestructiveAction: Identifiable {
        case leave, deleteGroup, withdraw, identity, remove(Member)
        var id: String {
            switch self {
            case .leave: "leave"
            case .deleteGroup: "group"
            case .withdraw: "withdraw"
            case .identity: "identity"
            case .remove(let member): member.id
            }
        }
        var title: String {
            switch self {
            case .leave: "Leave circle"
            case .deleteGroup: "Delete circle"
            case .withdraw: "Withdraw all my shares"
            case .identity: "Delete my identity"
            case .remove(let member): "Remove \(member.displayName)"
            }
        }
        var explanation: String {
            switch self {
            case .leave: "Your diary and personal wishlist stay private. Your circle shares are removed. Previously downloaded copies may remain on other devices until they reconnect."
            case .deleteGroup: "Permanently delete the circle, its feed, and its shared wishlist for everyone. Members keep their private diaries and personal wishlists."
            case .withdraw: "Remove all your current visit and wishlist shares. Pending wishlist shares are discarded; pending visit shares need your decision. Your personal wishlist stays private. Future movies and visits can still be shared explicitly."
            case .identity: "Permanently delete your server identity and diary, then erase this identity’s private cache, personal wishlist, and pending work. This cannot be undone. Owners must transfer ownership or delete their circle first."
            case .remove: "This person loses circle access and their shares are removed. Their private diary is not deleted."
            }
        }
    }
    var body: some View {
        List {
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
                Section("Your circle") {
                    if let group = model.group {
                        LabeledContent("Name", value: group.name)
                        LabeledContent("People", value: String(group.members.count))
                        LabeledContent("Your role", value: model.isOwner ? "Owner" : "Member")
                        if model.isOwner {
                            Button("Rename circle") { newName = group.name; renaming = true }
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
                                ShareLink("Share invite code", item: code)
                            } else { Text("Invites are disabled").foregroundStyle(.secondary) }
                            Button("Rotate invite code") { Task { await model.rotateInvite(enabled: true) } }
                            Button("Disable invites") { Task { await model.rotateInvite(enabled: false) } }
                                .disabled(group.joinCode == nil)
                        }
                        Button("Withdraw all my shares", role: .destructive) { action = .withdraw }
                        if !model.isOwner { Button("Leave circle", role: .destructive) { action = .leave } }
                    } else {
                        Button("Create or join a circle") { setup = true }.disabled(!model.isAuthenticated)
                    }
                }.disabled(model.isDemo)
                Section("Circle notifications") {
                    Toggle("New movie logs", isOn: Binding(
                        get: { model.currentPushPreferences?.logs ?? false },
                        set: { value in Task { await model.setCircleNotifications(logs: value,
                            wishlist: model.currentPushPreferences?.wishlist ?? false,
                            replies: model.currentPushPreferences?.replies ?? false,
                            reactions: model.currentPushPreferences?.reactions ?? false) } }))
                        .accessibilityIdentifier("circleLogNotifications")
                    Toggle("Wishlist additions", isOn: Binding(
                        get: { model.currentPushPreferences?.wishlist ?? false },
                        set: { value in Task { await model.setCircleNotifications(logs: model.currentPushPreferences?.logs ?? false,
                            wishlist: value, replies: model.currentPushPreferences?.replies ?? false,
                            reactions: model.currentPushPreferences?.reactions ?? false) } }))
                        .accessibilityIdentifier("circleWishlistNotifications")
                    Toggle("New replies", isOn: Binding(
                        get: { model.currentPushPreferences?.replies ?? false },
                        set: { value in Task { await model.setCircleNotifications(logs: model.currentPushPreferences?.logs ?? false,
                            wishlist: model.currentPushPreferences?.wishlist ?? false, replies: value,
                            reactions: model.currentPushPreferences?.reactions ?? false) } }))
                        .accessibilityIdentifier("circleReplyNotifications")
                    Toggle("Reactions to your logs", isOn: Binding(
                        get: { model.currentPushPreferences?.reactions ?? false },
                        set: { value in Task { await model.setCircleNotifications(logs: model.currentPushPreferences?.logs ?? false,
                            wishlist: model.currentPushPreferences?.wishlist ?? false,
                            replies: model.currentPushPreferences?.replies ?? false, reactions: value) } }))
                        .accessibilityIdentifier("circleReactionNotifications")
                    Text(model.pushStatus).font(.footnote).foregroundStyle(.secondary)
                    Text("Alerts are for this device and circle only and exclude your own activity. Names and movie titles can appear on your lock screen. Reviews and reply text stay in the app.")
                        .font(.footnote).foregroundStyle(.secondary)
                    Button("Retry notification setup") {
                        Task {
                            do { try model.loadPushSettings() } catch { model.pushError = error.localizedDescription; return }
                            if let preferences = model.currentPushPreferences, preferences.hasEnabledAlerts {
                                await model.setCircleNotifications(logs: preferences.logs, wishlist: preferences.wishlist,
                                    replies: preferences.replies, reactions: preferences.reactions)
                            } else { await model.refreshPushRegistration() }
                        }
                    }
                    Button("Open iOS notification settings") { UIApplication.shared.open(URL(string: UIApplication.openSettingsURLString)!) }
                }.disabled(model.isDemo || model.group == nil || !model.isAuthenticated || model.isPushBusy)
                if let group = model.group {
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
                                } else if model.isOwner {
                                    Menu {
                                        Button("Transfer ownership") { transferMember = member }
                                        Button("Remove member", role: .destructive) { action = .remove(member) }
                                    } label: { Image(systemName: "ellipsis.circle") }
                                        .accessibilityLabel("Manage \(member.displayName)")
                                }
                            }
                        }
                        if model.isOwner { Button("Delete circle", role: .destructive) { action = .deleteGroup } }
                    }.disabled(model.isDemo)
                }
                Section("Sync & identity") {
                    LabeledContent("Pending changes", value: String(model.pending.count))
                    if !model.conflicts.isEmpty {
                        NavigationLink("Resolve conflicting changes") { ConflictView() }
                    }
                    Button(model.isSyncing ? "Syncing…" : "Sync now", systemImage: "arrow.clockwise") {
                        Task { await model.sync() }
                    }.disabled(model.isSyncing || !model.isAuthenticated || model.isDemo)
                    ShareLink("Export local diary", item: model.diaryExport)
                    Button("Recover or switch identity") { recover = true }.disabled(model.isDemo)
                    Button("Delete identity and diary", role: .destructive) { action = .identity }
                        .disabled(!model.isAuthenticated || model.isDemo)
                }
                Section("Your privacy") {
                    if model.isDemo {
                        Text("Demo mode uses fictional activity and an isolated in-memory diary. Your real diary and credentials are not read or changed. Search only covers the sample catalog; account and group administration are disabled.")
                    } else {
                        Text("Your credential is stored only in this device’s Keychain. The app never stores your recovery code; save it in a password manager when it is shown.")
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
            .onChange(of: model.group?.joinCode) { copiedInvite = nil }
            .onChange(of: model.isOwner) { copiedInvite = nil }
            .task(id: copiedInvite?.id) {
                guard copiedInvite != nil else { return }
                try? await Task.sleep(for: .seconds(3))
                if !Task.isCancelled { copiedInvite = nil }
            }
            .sheet(isPresented: $setup) { GroupSetupView() }
            .sheet(isPresented: $recover) { RecoverIdentityView() }
            .confirmationDialog(action?.title ?? "", isPresented: Binding(get: { action != nil }, set: { if !$0 { action = nil } }), titleVisibility: .visible) {
                Button(action?.title ?? "Confirm", role: .destructive) {
                    let selected = action
                    action = nil
                    Task {
                        switch selected {
                        case .leave: await model.leaveGroup()
                        case .deleteGroup: await model.leaveGroup(delete: true)
                        case .withdraw: await model.withdrawShares()
                        case .identity: await model.deleteIdentity()
                        case .remove(let member): await model.removeMember(member)
                        case nil: break
                        }
                    }
                }
            } message: { Text(action?.explanation ?? "") }
            .alert("Rename circle", isPresented: $renaming) {
                TextField("Circle name", text: $newName)
                Button("Cancel", role: .cancel) {}
                Button("Rename") {
                    let name = newName.trimmed
                    Task { await model.renameGroup(to: name) }
                }
                .disabled(newName.trimmed.isEmpty || newName.trimmed.utf16.count > 80 || newName.trimmed == model.group?.name)
            } message: { Text("Everyone in the circle will see the new name.") }
            .confirmationDialog("Transfer ownership?", isPresented: Binding(get: { transferMember != nil }, set: { if !$0 { transferMember = nil } }), titleVisibility: .visible) {
                Button("Make \(transferMember?.displayName ?? "member") owner") {
                    if let member = transferMember { Task { await model.transfer(to: member.id) } }
                    transferMember = nil
                }
            } message: { Text("You will become a regular member. The new owner will control invites, membership, and circle deletion.") }
    }
}
