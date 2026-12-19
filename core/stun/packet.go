package stun

import (
	"encoding/binary"
	"errors"
	"fmt"
	"net"
	"strconv"
)

const (
	stunMagicCookie uint32 = 0x2112A442

	stunBindingRequest  uint16 = 0x0001
	stunBindingResponse uint16 = 0x0101

	attrMappedAddress    uint16 = 0x0001
	attrChangeRequest    uint16 = 0x0003
	attrXorMappedAddress uint16 = 0x0020
)

func buildSTUNBindingRequest(txID []byte, changeIPPort bool) []byte {
	var attrs []byte
	if changeIPPort {
		// CHANGE-REQUEST (0x0003), len=4, flags=0x06 (change IP + change port)
		attrs = []byte{0x00, 0x03, 0x00, 0x04, 0x00, 0x00, 0x00, 0x06}
	}
	pkt := make([]byte, 20+len(attrs))
	binary.BigEndian.PutUint16(pkt[0:2], stunBindingRequest)
	binary.BigEndian.PutUint16(pkt[2:4], uint16(len(attrs)))
	binary.BigEndian.PutUint32(pkt[4:8], stunMagicCookie)
	copy(pkt[8:20], txID[:12])
	copy(pkt[20:], attrs)
	return pkt
}

func parseSTUNBindingResponse(pkt []byte, expectedTxID []byte) (string, error) {
	if len(pkt) < 20 {
		return "", errors.New("short stun packet")
	}
	msgType := binary.BigEndian.Uint16(pkt[0:2])
	if msgType != stunBindingResponse {
		return "", fmt.Errorf("unexpected stun type 0x%04x", msgType)
	}
	msgLen := int(binary.BigEndian.Uint16(pkt[2:4]))
	if 20+msgLen > len(pkt) {
		return "", errors.New("truncated stun body")
	}
	for i := 0; i < 12; i++ {
		if pkt[8+i] != expectedTxID[i] {
			return "", errors.New("txid mismatch")
		}
	}

	var fallbackMapped string
	pos := 20
	end := 20 + msgLen
	for pos+4 <= end {
		attrType := binary.BigEndian.Uint16(pkt[pos : pos+2])
		attrLen := int(binary.BigEndian.Uint16(pkt[pos+2 : pos+4]))
		pos += 4
		if pos+attrLen > end {
			break
		}
		val := pkt[pos : pos+attrLen]
		switch attrType {
		case attrXorMappedAddress:
			if addr, err := decodeMappedAddr(val, true, pkt[4:20]); err == nil {
				return addr, nil
			}
		case attrMappedAddress:
			if addr, err := decodeMappedAddr(val, false, nil); err == nil {
				fallbackMapped = addr
			}
		}
		// Attributes are padded to 4-byte boundaries.
		pad := (4 - (attrLen % 4)) % 4
		pos += attrLen + pad
	}
	if fallbackMapped != "" {
		return fallbackMapped, nil
	}
	return "", errors.New("no mapped address in stun response")
}

func decodeMappedAddr(val []byte, xor bool, cookieAndTx []byte) (string, error) {
	if len(val) < 8 {
		return "", errors.New("short mapped address")
	}
	family := val[1]
	port := binary.BigEndian.Uint16(val[2:4])
	if xor {
		port ^= uint16(stunMagicCookie >> 16)
	}
	switch family {
	case 0x01: // IPv4
		ip := make([]byte, 4)
		copy(ip, val[4:8])
		if xor {
			for i := 0; i < 4; i++ {
				ip[i] ^= cookieAndTx[i]
			}
		}
		return net.JoinHostPort(net.IP(ip).String(), strconv.Itoa(int(port))), nil
	case 0x02: // IPv6
		if len(val) < 20 {
			return "", errors.New("short ipv6 mapped address")
		}
		ip := make([]byte, 16)
		copy(ip, val[4:20])
		if xor {
			for i := 0; i < 16; i++ {
				ip[i] ^= cookieAndTx[i]
			}
		}
		return net.JoinHostPort(net.IP(ip).String(), strconv.Itoa(int(port))), nil
	default:
		return "", fmt.Errorf("unknown address family %d", family)
	}
}
