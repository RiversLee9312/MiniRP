package com.minirp.app

import android.os.Bundle
import androidx.appcompat.app.AppCompatActivity

/** A test host using the production activity's theme and edge-to-edge window setup. */
class EdgeToEdgeTestActivity : AppCompatActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        configureMiniRPWindow()
    }
}
