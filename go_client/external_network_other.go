//go:build !windows

package main

import (
	"context"
	"errors"
	tlsclient "github.com/bogdanfinn/tls-client"
	"net"
	"net/http"
	"net/url"
	"syscall"
)

func setupPlatformNetwork()                       { setupGlobalResolver() }
func preparePlatformNetwork(checkOnly bool) error { return nil }
func platformStdinClosed(context.CancelFunc)      {}
func externalDialer(value net.Dialer) *net.Dialer { return &value }
func externalTLSOptions(options ...tlsclient.HttpClientOption) []tlsclient.HttpClientOption {
	return options
}
func externalListenUDP(ctx context.Context) (*net.UDPConn, error) {
	return net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4zero})
}
func externalHTTPProxy(req *http.Request) (*url.URL, error) { return http.ProxyFromEnvironment(req) }
func platformAddressInUse(err error) bool                   { return errors.Is(err, syscall.EADDRINUSE) }

func prepareTransportContext(ctx context.Context, vpn bool) context.Context {
	return ctx
}

func dialTransport(ctx context.Context, d net.Dialer, network, address string) (net.Conn, error) {
	return externalDialer(d).DialContext(ctx, network, address)
}

func rebindPlatformNetwork(*connectionPolicy, string) {}
