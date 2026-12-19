package web

import "embed"

//go:embed index.html qr.js css js
var Assets embed.FS
