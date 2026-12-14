import Foundation
import Combine

// Shared observable UI state (compiles cleanly with CLT swiftc without macro plugins).
final class UIModel: ObservableObject {
    static let shared = UIModel()
    @Published var selected: String? = nil
    @Published var editing: String? = nil
    @Published var depEditing: String? = nil
    @Published var depSelected: Set<String> = []
    @Published var renameTarget: String? = nil
    @Published var renameValue: String = ""
    @Published var newConfigName = ""
    @Published var showNew = false
    @Published var showLogs = false
    @Published var deleting = false
    @Published var iface: [String: String] = [:]
    @Published var peers: [[String: String]] = []
    @Published var newFieldKey: String = ""
    @Published var addingFieldSection: Int? = nil // -1 = Interface, >= 0 = Peer index

    var hasActiveModal: Bool {
        editing != nil || depEditing != nil || renameTarget != nil || showNew || showLogs || deleting
    }

    func openDependencies(for name: String, current: [String]) {
        depSelected = Set(current)
        depEditing = name
    }

    func closeDependencies() {
        depEditing = nil
        depSelected = []
    }
}
