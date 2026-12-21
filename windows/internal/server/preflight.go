package server

import (
	"context"
	"net/http"
	"time"
)

// Only the desktop may start a temporary core. No user-provided target URL.
func (c *Controller) preflight(w http.ResponseWriter, r *http.Request) {
	if !c.ops.TryLock() {
		writeErr(w, 409, "正在处理其他请求，请稍后再测")
		return
	}
	defer c.ops.Unlock()
	if c.closing || c.runner.IsRunning() {
		writeErr(w, 409, "运行状态已变化，请刷新后重新检测")
		return
	}
	st := c.store.Get()
	for _, node := range st.Nodes {
		if node.Tag != st.SelectedTag || node.Tag != r.URL.Query().Get("tag") {
			continue
		}
		ctx, cancel := context.WithTimeout(r.Context(), 8*time.Second)
		defer cancel()
		delay, err := c.runner.ProbeNode(ctx, node)
		if err != nil {
			writeErr(w, 502, "预检未通过，请检查网络或更换线路再测")
			return
		}
		writeJSON(w, 200, map[string]any{"tag": node.Tag, "delay_ms": delay})
		return
	}
	writeErr(w, 409, "请先选择线路，再重新检测")
}
