package main

import (
	"log"

	"golang.org/x/sys/windows"
)

// fatal reports an unrecoverable error. The release build has no console
// (-H=windowsgui), so the error is also shown in a message box.
func fatal(err error) {
	text, _ := windows.UTF16PtrFromString("Offbeat could not start:\n\n" + err.Error())
	title, _ := windows.UTF16PtrFromString("Offbeat")
	_, _ = windows.MessageBox(0, text, title, windows.MB_OK|windows.MB_ICONERROR)
	log.Fatal(err)
}
