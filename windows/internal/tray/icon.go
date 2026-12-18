package tray

import (
	"bytes"
	"encoding/binary"
)

// BuildIconICO generates a clean 32x32 RGBA Windows .ico file in memory (slate-blue rounded badge + crisp "W").
func BuildIconICO() []byte {
	const size = 32
	pixels := make([]byte, size*size*4) // BGRA bottom-up for BMP inside ICO

	// Simple 32x32 rounded square + crisp geometric "W" glyph.
	for y := 0; y < size; y++ {
		for x := 0; x < size; x++ {
			// Flip y because ICO DIB is bottom-up.
			iy := size - 1 - y
			offset := (iy*size + x) * 4

			// Distance from rounded square [2..29] with radius 7.
			alpha := roundedRectAlpha(x, y, 2, 2, 29, 29, 7)
			if alpha == 0 {
				continue
			}

			// Base slate-blue gradient (#2563EB -> #1D4ED8).
			r := uint8(30 + (y*16)/size)
			g := uint8(96 + (y*22)/size)
			b := uint8(235 - (y*20)/size)

			if isWGlyph(x, y) {
				r, g, b = 248, 250, 252
			}

			pixels[offset+0] = b
			pixels[offset+1] = g
			pixels[offset+2] = r
			pixels[offset+3] = alpha
		}
	}

	// AND mask: 32 bits per row = 4 bytes/row * 32 rows = 128 bytes (all zeros since alpha channel handles transparency).
	andMask := make([]byte, (size/8)*size)

	// BITMAPINFOHEADER (40 bytes)
	var dib bytes.Buffer
	_ = binary.Write(&dib, binary.LittleEndian, uint32(40))          // biSize
	_ = binary.Write(&dib, binary.LittleEndian, int32(size))         // biWidth
	_ = binary.Write(&dib, binary.LittleEndian, int32(size*2))       // biHeight (XOR + AND)
	_ = binary.Write(&dib, binary.LittleEndian, uint16(1))           // biPlanes
	_ = binary.Write(&dib, binary.LittleEndian, uint16(32))          // biBitCount
	_ = binary.Write(&dib, binary.LittleEndian, uint32(0))           // biCompression (BI_RGB)
	_ = binary.Write(&dib, binary.LittleEndian, uint32(len(pixels))) // biSizeImage
	_ = binary.Write(&dib, binary.LittleEndian, int32(0))
	_ = binary.Write(&dib, binary.LittleEndian, int32(0))
	_ = binary.Write(&dib, binary.LittleEndian, uint32(0))
	_ = binary.Write(&dib, binary.LittleEndian, uint32(0))
	dib.Write(pixels)
	dib.Write(andMask)

	// ICONDIR (6 bytes) + ICONDIRENTRY (16 bytes)
	var ico bytes.Buffer
	_ = binary.Write(&ico, binary.LittleEndian, uint16(0)) // reserved
	_ = binary.Write(&ico, binary.LittleEndian, uint16(1)) // type=ICO
	_ = binary.Write(&ico, binary.LittleEndian, uint16(1)) // count=1

	ico.WriteByte(byte(size))                                        // bWidth
	ico.WriteByte(byte(size))                                        // bHeight
	ico.WriteByte(0)                                                 // bColorCount
	ico.WriteByte(0)                                                 // bReserved
	_ = binary.Write(&ico, binary.LittleEndian, uint16(1))           // wPlanes
	_ = binary.Write(&ico, binary.LittleEndian, uint16(32))          // wBitCount
	_ = binary.Write(&ico, binary.LittleEndian, uint32(dib.Len()))   // dwBytesInRes
	_ = binary.Write(&ico, binary.LittleEndian, uint32(6+16))        // dwImageOffset
	ico.Write(dib.Bytes())

	return ico.Bytes()
}

func roundedRectAlpha(x, y, x0, y0, x1, y1, r int) uint8 {
	if x < x0 || x > x1 || y < y0 || y > y1 {
		return 0
	}
	dx := 0
	if x < x0+r {
		dx = x0 + r - x
	} else if x > x1-r {
		dx = x - (x1 - r)
	}
	dy := 0
	if y < y0+r {
		dy = y0 + r - y
	} else if y > y1-r {
		dy = y - (y1 - r)
	}
	if dx*dx+dy*dy <= r*r {
		return 255
	}
	return 0
}

func isWGlyph(x, y int) bool {
	if y < 10 || y > 22 {
		return false
	}
	t := float64(y-10) / 12.0 // 0 at top, 1 at bottom
	// Four strokes of 'W':
	// 1: (7,10) -> (11,22)
	// 2: (11,22) -> (16,13)
	// 3: (16,13) -> (20,22)
	// 4: (20,22) -> (24,10)
	near := func(target float64) bool {
		d := float64(x) - target
		if d < 0 {
			d = -d
		}
		return d <= 1.35
	}
	if near(7.5 + 3.5*t) {
		return true
	}
	if y >= 13 {
		t2 := float64(y-13) / 9.0
		if near(16.0 - 5.0*t2) || near(16.0 + 4.5*t2) {
			return true
		}
	}
	if near(24.0 - 3.5*t) {
		return true
	}
	return false
}
