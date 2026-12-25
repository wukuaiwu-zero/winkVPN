package com.winkvpn.android

import android.app.Activity
import android.widget.ArrayAdapter
import android.widget.ListView
import dev.liquidglass.components.GlassDialog

internal fun Activity.showChoices(title: String, labels: Array<String>, selected: Int, choose: (Int) -> Unit) {
    val list = ListView(this).apply {
        choiceMode = ListView.CHOICE_MODE_SINGLE
        adapter = ArrayAdapter(this@showChoices, android.R.layout.simple_list_item_single_choice, labels)
        if (selected in labels.indices) {
            setItemChecked(selected, true)
            setSelection(selected)
        }
        isNestedScrollingEnabled = true
    }
    val box = android.widget.FrameLayout(this).apply {
        addView(list, -1, minOf(dp(54) * labels.size, resources.displayMetrics.heightPixels / 3))
    }
    val close = GlassDialog.show(this, title, "", "", "取消", box)
    list.setOnItemClickListener { _, _, index, _ ->
        list.isEnabled = false
        close()
        choose(index)
    }
}
