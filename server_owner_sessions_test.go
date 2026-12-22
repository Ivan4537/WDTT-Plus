package main

import (
	"testing"
	"wdtt.local/pathprobe"
)

func ownerSessionRegistry(t *testing.T) accessIdentity {
	t.Helper()
	previous := accessRuntimes
	accessRuntimes = newAccessRuntimeRegistry()
	// An explicit client worker limit must not restrict the owner.
	configureAccessRuntime(1, 0)
	t.Cleanup(func() { accessRuntimes = previous })
	return accessIdentity{id: "main", password: "owner-fixture", isMain: true}
}

func ownerSessionWorker(t *testing.T, identity accessIdentity, device, session string, ref pathprobe.Worker, early bool) (*accessRuntime, *accessWorkerLease, *generationLeaseConn) {
	t.Helper()
	connection := &generationLeaseConn{}
	var runtime *accessRuntime
	var lease *accessWorkerLease
	var release func()
	var ok bool
	if early {
		runtime, lease, release, ok = acquireAccessWorkerSession(identity, connection)
		if ok && !activateAccessSession(lease, device, session) {
			release()
			t.Fatal("owner session activation failed")
		}
	} else {
		runtime, lease, release, ok = acquireAccessWorkerForSession(identity, connection, device, session, ref)
	}
	if !ok {
		t.Fatal("owner worker rejected")
	}
	t.Cleanup(release)
	return runtime, lease, connection
}

func assertOwnerWorkerActive(t *testing.T, lease *accessWorkerLease, connection *generationLeaseConn) {
	t.Helper()
	if lease.retired.Load() || connection.deadlineSet.Load() {
		t.Fatal("another owner device interrupted this worker")
	}
}

func TestOwnerSessionsRemainIndependent(t *testing.T) {
	for _, early := range []bool{false, true} {
		for _, sameSession := range []bool{false, true} {
			name := "authenticated"
			if early {
				name = "early_admission"
			}
			if sameSession {
				name += "/matching_session_ids"
			}
			t.Run(name, func(t *testing.T) {
				identity := ownerSessionRegistry(t)
				sessionA, sessionB := "owner-session-A-0001", "owner-session-B-0001"
				if sameSession {
					sessionB = sessionA
				}
				// Android and Windows send different persistent device IDs, while
				// worker slots and attempt numbers can coincide on every device.
				runtimeA, first, firstConn := ownerSessionWorker(t, identity, "0123456789abcdef", sessionA, pathprobe.Worker{Slot: 1, Attempt: 9}, early)
				runtimeB, second, secondConn := ownerSessionWorker(t, identity, "94c9bc25-7318-468a-8d81-9fb34a05d289", sessionB, pathprobe.Worker{Slot: 1, Attempt: 1}, early)
				_, third, thirdConn := ownerSessionWorker(t, identity, "linux-fixture-device", "owner-session-C-0001", pathprobe.Worker{Slot: 1, Attempt: 1}, early)
				assertOwnerWorkerActive(t, first, firstConn)
				assertOwnerWorkerActive(t, second, secondConn)
				assertOwnerWorkerActive(t, third, thirdConn)
				if runtimeA != runtimeB || runtimeA.activeWorkers != 3 {
					t.Fatal("owner traffic accounting was split or lost workers")
				}
			})
		}
	}
}

func TestOwnerReconnectionOnlyReplacesItsDevice(t *testing.T) {
	for _, early := range []bool{false, true} {
		name := "authenticated"
		if early {
			name = "early_admission"
		}
		t.Run(name, func(t *testing.T) {
			identity := ownerSessionRegistry(t)
			_, _, firstConn := ownerSessionWorker(t, identity, "android-fixture", "owner-session-A-0001", pathprobe.Worker{Slot: 1, Attempt: 9}, early)
			_, _, siblingConn := ownerSessionWorker(t, identity, "android-fixture", "owner-session-A-0001", pathprobe.Worker{Slot: 2, Attempt: 10}, early)
			_, other, otherConn := ownerSessionWorker(t, identity, "windows-fixture", "owner-session-B-0001", pathprobe.Worker{Slot: 1, Attempt: 1}, early)
			_, replacement, replacementConn := ownerSessionWorker(t, identity, "android-fixture", "owner-session-A-0002", pathprobe.Worker{Slot: 1, Attempt: 1}, early)
			if !firstConn.deadlineSet.Load() || !siblingConn.deadlineSet.Load() {
				t.Fatal("old workers of the reconnecting device were not stopped")
			}
			assertOwnerWorkerActive(t, other, otherConn)
			assertOwnerWorkerActive(t, replacement, replacementConn)
		})
	}
}

func TestOwnerWorkerSlotReplacementIsDeviceScoped(t *testing.T) {
	identity := ownerSessionRegistry(t)
	const session = "shared-session-fixture"
	_, first, firstConn := ownerSessionWorker(t, identity, "android-fixture", session, pathprobe.Worker{Slot: 1, Attempt: 1}, false)
	_, other, otherConn := ownerSessionWorker(t, identity, "windows-fixture", session, pathprobe.Worker{Slot: 1, Attempt: 1}, false)
	_, sibling, siblingConn := ownerSessionWorker(t, identity, "android-fixture", session, pathprobe.Worker{Slot: 2, Attempt: 1}, false)
	_, current, currentConn := ownerSessionWorker(t, identity, "android-fixture", session, pathprobe.Worker{Slot: 1, Attempt: 2}, false)
	if !first.retired.Load() || !firstConn.deadlineSet.Load() {
		t.Fatal("old worker slot was not replaced")
	}
	assertOwnerWorkerActive(t, other, otherConn)
	assertOwnerWorkerActive(t, sibling, siblingConn)
	assertOwnerWorkerActive(t, current, currentConn)
	if _, _, release, ok := acquireAccessWorkerForSession(identity, &generationLeaseConn{}, "android-fixture", session, pathprobe.Worker{Slot: 1, Attempt: 1}); ok {
		release()
		t.Fatal("an older worker attempt replaced the current slot")
	}
}

func TestOwnerModernSessionsPreserveUnidentifiedLegacyWorkers(t *testing.T) {
	identity := ownerSessionRegistry(t)
	legacy := &generationLeaseConn{}
	_, lease, release, ok := acquireAccessWorkerSession(identity, legacy)
	if !ok {
		t.Fatal("legacy worker rejected")
	}
	defer release()
	_, first, firstConn := ownerSessionWorker(t, identity, "android-fixture", "owner-session-A-0001", pathprobe.Worker{Slot: 1, Attempt: 1}, false)
	_, second, secondConn := ownerSessionWorker(t, identity, "windows-fixture", "owner-session-B-0001", pathprobe.Worker{Slot: 1, Attempt: 1}, false)
	ownerSessionWorker(t, identity, "android-fixture", "owner-session-A-0002", pathprobe.Worker{Slot: 1, Attempt: 1}, false)
	assertOwnerWorkerActive(t, lease, legacy)
	assertOwnerWorkerActive(t, second, secondConn)
	if lease.session != "" {
		t.Fatal("legacy worker was assigned to an unrelated device generation")
	}
	if !firstConn.deadlineSet.Load() || !first.retired.Load() {
		t.Fatal("modern device did not replace its own previous generation")
	}
}
