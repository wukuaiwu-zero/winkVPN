package server

import (
	"encoding/json"
	"errors"
	"fmt"
	"net/http"

	"winkvpn/core/config"
	"winkvpn/windows/internal/storage"
)

// Echoed by the phone after probing. Keep credentials out of this snapshot.
type quickConfig struct {
	Mode        string `json:"mode"`
	Selected    string `json:"selected"`
	LastUpdated string `json:"last_updated"`
	Game        string `json:"game"`
	Preset      string `json:"preset"`
	Console     string `json:"console"`
	Split       bool   `json:"split"`
	Download    string `json:"download"`
}

func quickConfigFor(s storage.Settings) quickConfig {
	return quickConfig{Mode: s.Mode, Selected: s.SelectedTag, LastUpdated: s.LastUpdated,
		Game: s.Game, Preset: s.ScenePreset, Console: s.CustomSwitchIP, Split: s.SplitDownload, Download: s.DownloadTag}
}

func (c *Controller) quickStart(w http.ResponseWriter, r *http.Request) {
	var body struct {
		Tag      string      `json:"tag"`
		Expected quickConfig `json:"expected"`
	}
	if json.NewDecoder(http.MaxBytesReader(w, r.Body, 16384)).Decode(&body) != nil || body.Tag == "" || body.Expected.Mode == "" {
		writeErr(w, 400, "缺少推荐线路或测评前的配置")
		return
	}
	c.ops.Lock()
	defer c.ops.Unlock()
	if r.Context().Err() != nil {
		return
	}
	if err := c.startRecommendedLocked(body.Expected, body.Tag, c.startBoostLocked); err != nil {
		writeErr(w, 409, err.Error())
		return
	}
	writeJSON(w, 200, c.Status())
}

// Keep the last comparison, selection and startup in one critical section.
func (c *Controller) startRecommendedLocked(expected quickConfig, tag string, start func() error) error {
	st := c.store.Get()
	if c.closing || c.runner.IsRunning() || quickConfigFor(st) != expected {
		return errors.New("加速状态或配置已变更，请重新选线")
	}
	valid := false
	for _, node := range st.Nodes {
		if node.Tag == tag && (st.Mode == config.ModeDownload || node.SupportsUDP) {
			valid = true
			break
		}
	}
	if !valid {
		return errors.New("推荐线路不适用于当前模式")
	}
	if st.SelectedTag == tag {
		return start()
	}
	if err := c.store.Update(func(next *storage.Settings) { next.SelectedTag = tag }); err != nil {
		return err
	}
	if err := start(); err != nil {
		if restore := c.store.Update(func(next *storage.Settings) { next.SelectedTag = st.SelectedTag }); restore != nil {
			return errors.Join(err, fmt.Errorf("恢复原线路失败: %w", restore))
		}
		return err
	}
	return nil
}

func (c *Controller) stopAndSleep(startedAt int64, power func(string) error) error {
	c.ops.Lock()
	defer c.ops.Unlock()
	if c.closing || c.runner.IsRunning() != (startedAt > 0) || c.runner.StartedAtUnix() != startedAt {
		return errors.New("加速会话已变更，请重新确认睡眠")
	}
	if err := errors.Join(c.runner.Stop(), c.cleanup()); err != nil {
		return fmt.Errorf("停止加速或恢复网络失败，已取消睡眠: %w", err)
	}
	return power("sleep")
}
