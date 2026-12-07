// Package buildinfo holds version information stamped in at link time.
//
//	go build -ldflags "-X github.com/Dominicode-s/offbeat/internal/buildinfo.Version=v0.1.0 -X github.com/Dominicode-s/offbeat/internal/buildinfo.Commit=abc1234"
package buildinfo

import "runtime/debug"

// Set with -ldflags -X. Left empty in plain `go build` output.
var (
	Version string
	Commit  string
)

// String returns a human-readable version, e.g. "v0.1.0 (abc1234)" or "dev (abc1234)".
func String() string {
	v, c := Version, Commit
	if c == "" {
		c = vcsRevision()
	}
	if v == "" {
		v = "dev"
	}
	if c == "" {
		return v
	}
	if len(c) > 7 {
		c = c[:7]
	}
	return v + " (" + c + ")"
}

// vcsRevision falls back to the revision the Go toolchain embeds when building inside a git checkout.
func vcsRevision() string {
	info, ok := debug.ReadBuildInfo()
	if !ok {
		return ""
	}
	for _, s := range info.Settings {
		if s.Key == "vcs.revision" {
			return s.Value
		}
	}
	return ""
}
