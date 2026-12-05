package main

import (
	"go/ast"
	"go/parser"
	"go/token"
	"os"
	"strings"
	"testing"
)

// Regression tripwire for future callers which bypass socket protection.
// Dependencies still require separate review when go.mod changes.
func TestExternalSocketConstructionInventory(t *testing.T) {
	files, err := os.ReadDir(".")
	if err != nil {
		t.Fatal(err)
	}
	for _, file := range files {
		name := file.Name()
		if !strings.HasSuffix(name, ".go") || strings.HasSuffix(name, "_test.go") {
			continue
		}
		tree, err := parser.ParseFile(token.NewFileSet(), name, nil, 0)
		if err != nil {
			t.Fatal(err)
		}
		for _, decl := range tree.Decls {
			fn, ok := decl.(*ast.FuncDecl)
			if !ok {
				continue
			}
			ast.Inspect(fn, func(node ast.Node) bool {
				call, ok := node.(*ast.CallExpr)
				if !ok {
					return true
				}
				selector, ok := call.Fun.(*ast.SelectorExpr)
				if !ok {
					return true
				}
				pkg, ok := selector.X.(*ast.Ident)
				if !ok {
					return true
				}
				switch pkg.Name + "." + selector.Sel.Name {
				case "net.Dial", "net.DialTimeout", "net.DialTCP", "net.DialUDP", "tls.Dial", "tls.DialWithDialer", "quic.DialAddr", "quic.DialAddrEarly":
					t.Errorf("uncontrolled external socket in %s/%s", name, fn.Name.Name)
				case "net.ListenUDP":
					if name != "external_network_other.go" && !(name == "socks5_server.go" && fn.Name.Name == "serveUDPAssociation") {
						t.Errorf("review packet socket in %s/%s", name, fn.Name.Name)
					}
				case "tlsclient.NewHttpClient":
					protected := false
					for _, arg := range call.Args {
						if c, ok := arg.(*ast.CallExpr); ok {
							if ident, ok := c.Fun.(*ast.Ident); ok && ident.Name == "externalTLSOptions" {
								protected = true
							}
						}
					}
					if !protected {
						t.Errorf("VK HTTP client bypasses protection in %s", name)
					}
				}
				return true
			})
		}
	}
}
