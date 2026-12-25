package com.winkvpn.android

import android.content.Context
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView

internal class RemoteTabViews {
    internal data class Callbacks(
        val onToggleConfig: () -> Unit,
        val onSaveConfig: () -> Unit,
        val onQuick: () -> Unit,
        val onWatch: () -> Unit,
        val onWake: () -> Unit,
        val onRetry: () -> Unit,
        val onToggleMode: () -> Unit,
        val onToggleBoost: () -> Unit,
        val onTestNat: () -> Unit,
        val onFilterUdp: () -> Unit,
        val onFilterAll: () -> Unit,
        val onTestSpeed: () -> Unit,
        val onSleep: () -> Unit,
        val onShutdown: () -> Unit,
        val onCancelShutdown: () -> Unit
    )

    lateinit var remoteTargetDot: View
    lateinit var remoteTargetTitle: TextView
    lateinit var remoteConfigToggleBtn: Button
    lateinit var remoteConfigCard: LinearLayout
    lateinit var quickPanel: LinearLayout
    lateinit var quickButton: Button
    lateinit var quickHint: TextView
    lateinit var watchButton: Button
    lateinit var pcIpInput: EditText
    lateinit var pcPortInput: EditText
    lateinit var pcMacInput: EditText
    lateinit var remoteOfflineDeck: LinearLayout
    lateinit var remoteOfflineTitle: TextView
    lateinit var remoteOfflineHint: TextView
    lateinit var remoteWakeBtn: Button
    lateinit var remoteRetryBtn: Button
    lateinit var remoteOnlineWrap: LinearLayout
    lateinit var remoteNodeRegion: TextView
    lateinit var remoteNodeName: TextView
    lateinit var remoteNodeProto: TextView
    lateinit var remoteModeBtn: Button
    lateinit var remoteOrbital: QuantumOrbitalView
    lateinit var remoteBoostBtn: Button
    lateinit var remoteNatVal: TextView
    lateinit var remoteNatDetail: TextView
    lateinit var remoteNatBtn: Button
    lateinit var remoteLatencyVal: TextView
    lateinit var remoteDownVal: TextView
    lateinit var remoteWaveform: PulseWaveformView
    lateinit var remoteFilterUdpBtn: Button
    lateinit var remoteFilterAllBtn: Button
    lateinit var remoteTestSpeedBtn: Button
    lateinit var remoteNodeListWrap: LinearLayout

    fun build(ctx: Context, cb: Callbacks): ScrollView {
        val scroll = ScrollView(ctx).apply {
            isVerticalScrollBarEnabled = false
        }
        val content = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(0, 0, 0, ctx.dp(24))
        }

        // Compact PC Target Bar
        val targetBar = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            background = ctx.roundedSurface(P.SURFACE, P.BORDER, 16f, 1)
            setPadding(ctx.dp(14), ctx.dp(10), ctx.dp(10), ctx.dp(10))
        }
        remoteTargetDot = View(ctx).apply {
            background = GradientDrawable().apply {
                shape = GradientDrawable.OVAL
                setColor(Color.parseColor("#9CA3AF"))
            }
        }
        remoteTargetTitle = TextView(ctx).apply {
            text = "未配置台式机"
            textSize = 13f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.TEXT))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        remoteConfigToggleBtn = ctx.makePillBtn("配置 ▾", P.WELL, P.TEXT_SEC, cb.onToggleConfig)
        targetBar.addView(remoteTargetDot, LinearLayout.LayoutParams(ctx.dp(8), ctx.dp(8)).apply { rightMargin = ctx.dp(8) })
        targetBar.addView(remoteTargetTitle, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = ctx.dp(8) })
        targetBar.addView(remoteConfigToggleBtn)
        content.addView(targetBar, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(12)
        })

        // Expandable PC Connection Config Card
        remoteConfigCard = ctx.makeWhiteCard().apply { visibility = View.GONE }
        remoteConfigCard.addView(TextView(ctx).apply {
            text = "台式机连接与唤醒参数"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
            setPadding(0, 0, 0, ctx.dp(10))
        })
        val ipRow = LinearLayout(ctx).apply { orientation = LinearLayout.HORIZONTAL }
        pcIpInput = ctx.makeEditText("台式机 IP（例 192.168.1.50）")
        pcPortInput = ctx.makeEditText("17890")
        ipRow.addView(pcIpInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 2.2f).apply { rightMargin = ctx.dp(8) })
        ipRow.addView(pcPortInput, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteConfigCard.addView(ipRow, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(8)
        })
        pcMacInput = ctx.makeEditText("MAC 地址（WOL 唤醒用）")
        remoteConfigCard.addView(pcMacInput, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(12)
        })
        val saveConnBtn = ctx.makeSolidButton("保存并连接台式机", P.SOLID_BTN_BG, P.SOLID_BTN_TEXT, 44, cb.onSaveConfig)
        remoteConfigCard.addView(saveConnBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(44)))
        content.addView(remoteConfigCard, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(12)
        })

        quickPanel = ctx.makeWhiteCard()
        quickButton = ctx.makeSolidButton("唤醒并加速 Switch", P.SOLID_BTN_BG, P.SOLID_BTN_TEXT, 48, cb.onQuick)
        quickPanel.addView(quickButton, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(48)))
        quickHint = TextView(ctx).apply {
            textSize = 12.5f
            setTextColor(Color.parseColor(P.TEXT_SEC))
            setPadding(0, ctx.dp(9), 0, 0)
            setLineSpacing(ctx.dp(2).toFloat(), 1f)
        }
        quickPanel.addView(quickHint)
        watchButton = ctx.makeSolidButton("下载后睡眠", P.WELL, P.TEXT, 42, cb.onWatch)
        watchButton.visibility = View.GONE
        quickPanel.addView(watchButton, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(42)).apply {
            topMargin = ctx.dp(10)
        })
        content.addView(quickPanel, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(12)
        })

        // State A: Offline / Sleeping WOL Wakeup Deck
        remoteOfflineDeck = ctx.makeObsidianDeck()
        remoteOfflineTitle = TextView(ctx).apply {
            text = "尚未连接台式机"
            textSize = 18f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CABIN_TEXT))
        }
        remoteOfflineDeck.addView(remoteOfflineTitle)
        remoteOfflineHint = TextView(ctx).apply {
            text = "首次连接或手机 IP 变化时，请在电脑「手机遥控」确认地址。电脑休眠时可尝试一键唤醒。"
            textSize = 12.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
            setLineSpacing(ctx.dp(2).toFloat(), 1f)
            setPadding(0, ctx.dp(6), 0, ctx.dp(18))
        }
        remoteOfflineDeck.addView(remoteOfflineHint)
        remoteWakeBtn = ctx.makeSolidButton("仅唤醒台式机 (WOL)", P.CYAN, P.ON_CYAN, 50, cb.onWake)
        remoteRetryBtn = ctx.makeSolidButton("立即重连", P.CABIN_WELL, P.CABIN_TEXT, 44, cb.onRetry)
        remoteOfflineDeck.addView(remoteWakeBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(50)).apply {
            bottomMargin = ctx.dp(10)
        })
        remoteOfflineDeck.addView(remoteRetryBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(44)))
        content.addView(remoteOfflineDeck, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(14)
        })

        // State B: Connected Native Control Console
        remoteOnlineWrap = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            visibility = View.GONE
        }

        // B1. Obsidian Switch Gateway Deck
        val gwDeck = ctx.makeObsidianDeck()
        val gwTop = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, ctx.dp(14))
        }
        val gwNodeCol = LinearLayout(ctx).apply { orientation = LinearLayout.VERTICAL }
        val gwNodeLine = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        remoteNodeRegion = TextView(ctx).apply {
            text = "--"
            textSize = 10f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.CABIN_CHIP_TEXT))
            background = ctx.roundedSurface(P.CABIN_CHIP_BG, null, 6f, 0)
            setPadding(ctx.dp(6), ctx.dp(2), ctx.dp(6), ctx.dp(2))
        }
        remoteNodeName = TextView(ctx).apply {
            text = "未选择节点"
            textSize = 15f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CABIN_TEXT))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        }
        gwNodeLine.addView(remoteNodeRegion, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = ctx.dp(7) })
        gwNodeLine.addView(remoteNodeName, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteNodeProto = TextView(ctx).apply {
            text = "UDP 联机透明网关"
            textSize = 11.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
            setPadding(0, ctx.dp(3), 0, 0)
        }
        gwNodeCol.addView(gwNodeLine)
        gwNodeCol.addView(remoteNodeProto)

        remoteModeBtn = ctx.makePillBtn("仅 Switch", P.CABIN_CHIP_BG, P.CABIN_TEXT, cb.onToggleMode)
        gwTop.addView(gwNodeCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = ctx.dp(8) })
        gwTop.addView(remoteModeBtn)
        gwDeck.addView(gwTop)

        remoteOrbital = QuantumOrbitalView(ctx).apply {
            onActionClick = cb.onToggleBoost
        }
        gwDeck.addView(
            remoteOrbital,
            LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(204)).apply {
                bottomMargin = ctx.dp(8)
            }
        )

        remoteBoostBtn = ctx.makeSolidButton("开启 Switch 加速", P.CYAN, P.ON_CYAN, 46, cb.onToggleBoost)
        gwDeck.addView(remoteBoostBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(46)).apply {
            bottomMargin = ctx.dp(12)
        })

        // Big-typography NAT + Telemetry row (No sparkline!)
        val telRow = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            isBaselineAligned = false
        }
        val natWell = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            background = ctx.roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 15f, 1)
            setPadding(ctx.dp(12), ctx.dp(10), ctx.dp(12), ctx.dp(10))
        }
        val natTopLine = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        natTopLine.addView(TextView(ctx).apply {
            text = "链路探测"
            textSize = 10.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteNatBtn = ctx.makePillBtn("测 UDP", P.CABIN_CHIP_BG, P.CABIN_TEXT, cb.onTestNat)
        natTopLine.addView(remoteNatBtn)
        natWell.addView(natTopLine)

        remoteNatVal = TextView(ctx).apply {
            text = "未检测"
            textSize = 22f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.CABIN_TEXT))
            setPadding(0, ctx.dp(2), 0, 0)
        }
        remoteNatDetail = TextView(ctx).apply {
            text = "开启加速后可检测"
            textSize = 10.5f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
            maxLines = 3
            ellipsize = TextUtils.TruncateAt.END
        }
        natWell.addView(remoteNatVal)
        natWell.addView(remoteNatDetail)

        val statsCol = LinearLayout(ctx).apply { orientation = LinearLayout.VERTICAL }
        val latWell = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            background = ctx.roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 12f, 1)
            setPadding(ctx.dp(10), ctx.dp(7), ctx.dp(10), ctx.dp(7))
        }
        latWell.addView(TextView(ctx).apply {
            text = "探测延迟"
            textSize = 10f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        remoteLatencyVal = TextView(ctx).apply {
            text = "-- ms"
            textSize = 14f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(P.CABIN_TEXT))
        }
        latWell.addView(remoteLatencyVal)

        val downWell = LinearLayout(ctx).apply {
            orientation = LinearLayout.VERTICAL
            background = ctx.roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 12f, 1)
            setPadding(ctx.dp(10), ctx.dp(7), ctx.dp(10), ctx.dp(7))
        }
        downWell.addView(TextView(ctx).apply {
            text = "下载速率"
            textSize = 10f
            setTextColor(Color.parseColor(P.CABIN_MUTED))
        })
        remoteDownVal = TextView(ctx).apply {
            text = "0 B/s"
            textSize = 14f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(if (P.IS_CABIN_DARK) P.CYAN_BRIGHT else P.CYAN))
        }
        downWell.addView(remoteDownVal)

        statsCol.addView(latWell, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f).apply { bottomMargin = ctx.dp(6) })
        statsCol.addView(downWell, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))

        telRow.addView(natWell, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1.45f).apply { rightMargin = ctx.dp(8) })
        telRow.addView(statsCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        val diagnostics = ctx.makeObsidianDeck()
        diagnostics.addView(telRow, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply {
            bottomMargin = ctx.dp(10)
        })

        // Smooth Bezier Pulse Waveform
        remoteWaveform = PulseWaveformView(ctx).apply {
            background = ctx.roundedSurface(P.CABIN_WELL, P.CABIN_BORDER, 12f, 1)
        }
        diagnostics.addView(remoteWaveform, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(46)))

        // B2. Quick Node List Card
        val nodeListCard = ctx.makeWhiteCard()
        val nlHead = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, ctx.dp(10))
        }
        nlHead.addView(TextView(ctx).apply {
            text = "节点列表"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        remoteFilterUdpBtn = ctx.makePillBtn("UDP", P.CYAN_SOFT, P.CYAN_INK, cb.onFilterUdp)
        remoteFilterAllBtn = ctx.makePillBtn("全部", P.WELL, P.TEXT_SEC, cb.onFilterAll)
        remoteTestSpeedBtn = ctx.makePillBtn("测 HTTP", P.WELL, P.TEXT, cb.onTestSpeed)
        nlHead.addView(remoteFilterUdpBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = ctx.dp(5) })
        nlHead.addView(remoteFilterAllBtn, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = ctx.dp(6) })
        nlHead.addView(remoteTestSpeedBtn)
        nodeListCard.addView(nlHead)

        remoteNodeListWrap = LinearLayout(ctx).apply { orientation = LinearLayout.VERTICAL }
        nodeListCard.addView(remoteNodeListWrap)
        // B3. Remote PC Power Dock
        val powerCard = ctx.makeWhiteCard()
        val pHead = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setPadding(0, 0, 0, ctx.dp(10))
        }
        pHead.addView(TextView(ctx).apply {
            text = "台式机远程电源"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
        }, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f))
        pHead.addView(TextView(ctx).apply {
            text = "免切屏操控"
            textSize = 11f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.CORAL_INK))
            background = ctx.roundedSurface(P.CORAL_SOFT, null, 999f, 0)
            setPadding(ctx.dp(9), ctx.dp(3), ctx.dp(9), ctx.dp(3))
        })
        powerCard.addView(pHead)

        val pRow = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            isBaselineAligned = false
        }
        val sleepBtn = ctx.makeSolidButton("睡眠", P.WELL, P.TEXT, 42, cb.onSleep)
        val shutdownBtn = ctx.makeSolidButton("60秒关机", P.CORAL_SOFT, P.CORAL_INK, 42, cb.onShutdown)
        val cancelBtn = ctx.makeSolidButton("取消关机", P.WELL, P.TEXT, 42, cb.onCancelShutdown)
        pRow.addView(sleepBtn, LinearLayout.LayoutParams(0, ctx.dp(42), 1f).apply { rightMargin = ctx.dp(7) })
        pRow.addView(shutdownBtn, LinearLayout.LayoutParams(0, ctx.dp(42), 1f).apply { rightMargin = ctx.dp(7) })
        pRow.addView(cancelBtn, LinearLayout.LayoutParams(0, ctx.dp(42), 1f))
        powerCard.addView(pRow)
        val pages = listOf(gwDeck, nodeListCard, diagnostics, powerCard)
        val sections = dev.liquidglass.components.GlassTabs(ctx).apply {
            options = listOf("加速", "节点", "链路", "电源")
            onSelectionChanged = { index, _ ->
                pages.forEachIndexed { i, page -> page.visibility = if (index == i) View.VISIBLE else View.GONE }
            }
        }
        remoteOnlineWrap.addView(sections, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ctx.dp(48)).apply {
            bottomMargin = ctx.dp(10)
        })
        pages.forEachIndexed { i, page ->
            page.visibility = if (i == 0) View.VISIBLE else View.GONE
            remoteOnlineWrap.addView(page)
        }

        content.addView(remoteOnlineWrap)
        scroll.addView(content)
        return scroll
    }

    fun buildNodeRow(
        ctx: Context,
        node: RemoteNode,
        selected: Boolean,
        delayMs: Int?,
        onSelect: (String) -> Unit
    ): LinearLayout {
        val row = LinearLayout(ctx).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            background = ctx.rippleSurface(
                if (selected) P.CYAN_SOFT else P.SURFACE_HOVER,
                if (selected) P.CYAN else null,
                P.RIPPLE,
                14f
            )
            setPadding(ctx.dp(12), ctx.dp(11), ctx.dp(12), ctx.dp(11))
            setOnClickListener {
                it.hapticTap()
                onSelect(node.tag)
            }
        }
        val badge = TextView(ctx).apply {
            text = regionCode(node.region)
            textSize = 10f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(Color.parseColor(if (selected) P.ON_CYAN else P.TEXT_SEC))
            background = ctx.roundedSurface(if (selected) P.CYAN else P.WELL, null, 7f, 0)
            setPadding(ctx.dp(7), ctx.dp(3), ctx.dp(7), ctx.dp(3))
        }
        val infoCol = LinearLayout(ctx).apply { orientation = LinearLayout.VERTICAL }
        infoCol.addView(TextView(ctx).apply {
            text = node.tag
            textSize = 13.5f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor(P.TEXT))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        })
        val subParts = mutableListOf(node.type.uppercase())
        node.tags.take(2).forEach { subParts.add(it) }
        infoCol.addView(TextView(ctx).apply {
            text = subParts.joinToString(" · ")
            textSize = 11f
            setTextColor(Color.parseColor(if (selected) P.CYAN_INK else P.MUTED))
            maxLines = 1
            ellipsize = TextUtils.TruncateAt.END
        })

        val latText = TextView(ctx).apply {
            text = when {
                delayMs == null -> "--"
                delayMs < 0 -> "超时"
                else -> "${delayMs}ms"
            }
            textSize = 12f
            typeface = Typeface.create(Typeface.MONOSPACE, Typeface.BOLD)
            setTextColor(
                Color.parseColor(
                    when {
                        delayMs == null -> P.MUTED
                        delayMs < 0 -> P.CORAL_INK
                        delayMs < 80 -> P.MINT_INK
                        delayMs < 160 -> P.WARN_INK
                        else -> P.CORAL_INK
                    }
                )
            )
        }
        row.addView(badge, LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { rightMargin = ctx.dp(10) })
        row.addView(infoCol, LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f).apply { rightMargin = ctx.dp(8) })
        row.addView(latText)
        return row
    }
}
