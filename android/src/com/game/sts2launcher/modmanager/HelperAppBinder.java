package com.game.sts2launcher.modmanager;

import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.ServiceConnection;
import android.content.pm.ResolveInfo;
import android.content.pm.ServiceInfo;
import android.os.IBinder;
import android.util.Log;

import java.util.HashMap;
import java.util.List;
import java.util.Map;

// Issue #104 — keep helper apps (e.g. the AI-mode inference server companion)
// alive while the game is on screen.
//
// A helper app's foreground service runs at oom_score_adj 200, below the game
// (0). When the game pushes the device to its memory limit, lmkd reaps the
// helper before the game even though the game depends on it. Android raises a
// process to roughly "visible" (adj 100) while a higher-priority process holds
// a binding to one of its services, so the launcher binds to any exported
// service that declares ACTION_BIND_HELPER.
//
// Deliberate choices:
//   - No BIND_AUTO_CREATE: the launcher never wakes a helper. The binding only
//     attaches once the helper has brought that service up itself, so users
//     who are not running a helper see no change.
//   - No BIND_IMPORTANT: at equal adj lmkd prefers the heaviest process, which
//     would be the game. Losing the helper is the recoverable outcome.
final class HelperAppBinder {
	static final String ACTION_BIND_HELPER =
			"com.game.sts2launcher.modmanager.action.BIND_HELPER";

	private static final String TAG = "STS2Mobile";
	private static final int MAX_HELPERS = 4;

	private final Context appContext;
	private final Map<ComponentName, ServiceConnection> connections = new HashMap<>();

	HelperAppBinder(Context context) {
		appContext = context.getApplicationContext();
	}

	// Discovers helper services and binds to the ones not bound yet. Safe to
	// call repeatedly (onCreate, onResume): a helper installed or revived while
	// the launcher is running gets picked up on the next call.
	void refresh() {
		try {
			List<ResolveInfo> found = appContext.getPackageManager()
					.queryIntentServices(new Intent(ACTION_BIND_HELPER), 0);
			for (ResolveInfo ri : found) {
				ServiceInfo si = ri.serviceInfo;
				if (si == null || !si.exported || appContext.getPackageName().equals(si.packageName)) {
					continue;
				}
				ComponentName cn = new ComponentName(si.packageName, si.name);
				if (connections.containsKey(cn)) {
					continue;
				}
				if (connections.size() >= MAX_HELPERS) {
					Log.w(TAG, "[HelperBind] limit reached, skipping " + cn.flattenToShortString());
					break;
				}
				bind(cn);
			}
		} catch (Exception e) {
			Log.w(TAG, "[HelperBind] refresh failed: " + e);
		}
	}

	void release() {
		for (Map.Entry<ComponentName, ServiceConnection> e : connections.entrySet()) {
			try {
				appContext.unbindService(e.getValue());
			} catch (Exception ex) {
				Log.w(TAG, "[HelperBind] unbind failed for " + e.getKey().flattenToShortString() + ": " + ex);
			}
		}
		connections.clear();
	}

	private void bind(final ComponentName cn) {
		ServiceConnection conn = new ServiceConnection() {
			@Override
			public void onServiceConnected(ComponentName name, IBinder service) {
				Log.i(TAG, "[HelperBind] connected " + cn.flattenToShortString());
			}

			@Override
			public void onServiceDisconnected(ComponentName name) {
				// Helper process died. The binding stays registered and
				// reattaches by itself when the helper brings the service back.
				Log.i(TAG, "[HelperBind] disconnected " + cn.flattenToShortString());
			}

			@Override
			public void onBindingDied(ComponentName name) {
				// Binding is permanently dead (e.g. helper was reinstalled).
				// Drop it so the next refresh() binds again.
				Log.i(TAG, "[HelperBind] binding died " + cn.flattenToShortString());
				ServiceConnection self = connections.remove(cn);
				if (self != null) {
					try {
						appContext.unbindService(self);
					} catch (Exception ignored) {
					}
				}
			}
		};

		boolean accepted = false;
		try {
			Intent intent = new Intent(ACTION_BIND_HELPER).setComponent(cn);
			accepted = appContext.bindService(intent, conn, 0);
		} catch (Exception e) {
			Log.w(TAG, "[HelperBind] bind threw for " + cn.flattenToShortString() + ": " + e);
		}

		if (accepted) {
			connections.put(cn, conn);
			Log.i(TAG, "[HelperBind] bound " + cn.flattenToShortString() + " (waiting for helper to start it)");
		} else {
			// bindService can leave a dangling registration even when it
			// returns false; release it.
			try {
				appContext.unbindService(conn);
			} catch (Exception ignored) {
			}
			Log.w(TAG, "[HelperBind] bind rejected for " + cn.flattenToShortString());
		}
	}
}
