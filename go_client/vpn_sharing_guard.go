package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"io"
	"net/netip"
	"regexp"
)

type sharingGuardRequest struct {
	Interface string   `json:"interface"`
	VPNIndex  uint32   `json:"vpn_index"`
	Subnets   []string `json:"subnets"`
	HostVPN   bool     `json:"host_vpn,omitempty"`
	Mobile    bool     `json:"mobile,omitempty"`
	Release   bool     `json:"release"`
}

var sharingInterfaceID = regexp.MustCompile(`^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$`)

// The installer uses this only to remove an unused layer after lease recovery.
const emptySharingInterface = "00000000-0000-0000-0000-000000000000"

func readSharingGuardRequest(input io.Reader) (sharingGuardRequest, error) {
	var request sharingGuardRequest
	data, err := io.ReadAll(io.LimitReader(input, 4097))
	if err != nil || len(data) > 4096 {
		return request, errors.New("invalid sharing guard size")
	}
	decoder := json.NewDecoder(bytes.NewReader(data))
	decoder.DisallowUnknownFields()
	if err = decoder.Decode(&request); err != nil {
		return request, errors.New("invalid sharing guard request")
	}
	if request.HostVPN && (!request.Mobile || request.VPNIndex == 0 || len(request.Subnets) != 1) {
		return request, errors.New("invalid host VPN sharing binding")
	}
	if request.Interface == emptySharingInterface && (!request.Release || request.VPNIndex != 0 || len(request.Subnets) != 0 || request.Mobile || request.HostVPN) {
		return request, errors.New("invalid empty sharing cleanup")
	}
	if decoder.Decode(new(any)) != io.EOF || !sharingInterfaceID.MatchString(request.Interface) || request.VPNIndex > 0xffffff || len(request.Subnets) > 8 || request.Release && request.VPNIndex != 0 {
		return request, errors.New("invalid sharing guard configuration")
	}
	for _, value := range request.Subnets {
		prefix, err := netip.ParsePrefix(value)
		if err != nil || !prefix.Addr().Is4() || !prefix.Addr().IsPrivate() || prefix.Bits() < 24 || prefix.Bits() > 30 || prefix != prefix.Masked() {
			return request, errors.New("invalid sharing guard subnet")
		}
	}
	return request, nil
}
