package app.devicecloud.backup.platform

import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.provider.DocumentsContract
import java.util.concurrent.LinkedBlockingQueue

/** Opens the system picker for the tests and keeps the permission of what was chosen. */
class PickerActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (savedInstanceState != null) return
        val picker = Intent(intent.getStringExtra(EXTRA_PICKER_ACTION))
            .putExtra(DocumentsContract.EXTRA_INITIAL_URI, intent.data)
        if (picker.action == Intent.ACTION_OPEN_DOCUMENT) {
            picker.addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")
        }
        startActivityForResult(picker, 1)
    }

    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        val uri = data?.data
        if (resultCode == RESULT_OK && uri != null) {
            SafPermissions(this).take(uri)
            chosen.put(uri)
        }
        finish()
    }

    companion object {
        const val EXTRA_PICKER_ACTION = "picker"
        val chosen = LinkedBlockingQueue<Uri>()
    }
}
