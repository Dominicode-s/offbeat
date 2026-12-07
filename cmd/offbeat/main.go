// Command offbeat is the Offbeat desktop client.
package main

import (
	"image/color"
	"log"

	"github.com/hajimehoshi/ebiten/v2"
	"github.com/hajimehoshi/ebiten/v2/ebitenutil"

	"github.com/Dominicode-s/offbeat/internal/buildinfo"
)

// app is a placeholder until the screen router lands (#5).
type app struct{}

func (app) Update() error { return nil }

func (app) Draw(screen *ebiten.Image) {
	screen.Fill(color.RGBA{0x13, 0x12, 0x11, 0xff})
	ebitenutil.DebugPrint(screen, "Offbeat "+buildinfo.String())
}

func (app) Layout(w, h int) (int, int) { return w, h }

func main() {
	ebiten.SetWindowTitle("Offbeat")
	ebiten.SetWindowSize(1280, 720)
	ebiten.SetWindowResizingMode(ebiten.WindowResizingModeEnabled)
	if err := ebiten.RunGame(app{}); err != nil {
		log.Fatal(err)
	}
}
