package main

import (
	"path/filepath"
	"testing"

	"golang.org/x/sys/windows"
)

func TestWarpConfigWindowsDaclSurvivesAtomicReplacement(t *testing.T) {
	path := filepath.Join(t.TempDir(), "warp.json")
	user, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil {
		t.Fatal(err)
	}
	expected := "D:P(A;;FA;;;SY)"
	if !user.User.Sid.IsWellKnown(windows.WinLocalSystemSid) {
		expected += "(A;;FA;;;" + user.User.Sid.String() + ")"
	}
	want, err := windows.SecurityDescriptorFromString(expected)
	if err != nil {
		t.Fatal(err)
	}
	for i := 0; i < 2; i++ {
		if err := saveWarpMasqueConfig(path, testWarpMasqueConfig(t)); err != nil {
			t.Fatal(err)
		}
		sd, err := windows.GetNamedSecurityInfo(path, windows.SE_FILE_OBJECT, windows.DACL_SECURITY_INFORMATION)
		if err != nil {
			t.Fatal(err)
		}
		if sd.String() != want.String() {
			t.Fatalf("unexpected secret file ACL: %s", sd.String())
		}
		if _, err := loadWarpMasqueConfig(path); err != nil {
			t.Fatal(err)
		}
	}
}

func TestPrivateFileCreationRejectsInvalidPath(t *testing.T) {
	if file, err := createPrivateTemp("invalid\x00path"); err == nil || file != nil {
		t.Fatal("invalid path accepted")
	}
}
