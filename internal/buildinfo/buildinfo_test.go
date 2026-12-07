package buildinfo

import "testing"

func TestString(t *testing.T) {
	oldV, oldC := Version, Commit
	t.Cleanup(func() { Version, Commit = oldV, oldC })

	tests := []struct {
		version, commit, want string
	}{
		{"v0.1.0", "abc1234def", "v0.1.0 (abc1234)"},
		{"v0.1.0", "abc", "v0.1.0 (abc)"},
		{"", "abc1234", "dev (abc1234)"},
	}
	for _, tt := range tests {
		Version, Commit = tt.version, tt.commit
		if got := String(); got != tt.want {
			t.Errorf("String() with Version=%q Commit=%q = %q, want %q", tt.version, tt.commit, got, tt.want)
		}
	}
}
