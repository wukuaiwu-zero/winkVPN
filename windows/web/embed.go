package web

import "embed"

//go:embed index.html qr.js favicon.ico icon-192.png apple-touch-icon.png css js fonts
var Assets embed.FS
