package web

import "embed"

//go:embed index.html style.css app.js qr.js
var Assets embed.FS
