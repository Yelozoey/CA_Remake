import android.os.SystemClock;
import android.view.InputDevice;
import android.view.InputEvent;
import android.view.MotionEvent;

import java.lang.reflect.Method;

/** Sends the move-and-look gesture through Android's input dispatcher on a test emulator. */
public final class AndroidTwoFinger {
    private static final int WAIT_FOR_RESULT = 1;
    private final Object input;
    private final Method inject;
    private final MotionEvent.PointerProperties[] pointers = new MotionEvent.PointerProperties[2];
    private final MotionEvent.PointerCoords[] coordinates = new MotionEvent.PointerCoords[2];
    private final long downTime = SystemClock.uptimeMillis();

    private AndroidTwoFinger() throws ReflectiveOperationException {
        Class<?> manager = Class.forName("android.hardware.input.InputManagerGlobal");
        input = manager.getMethod("getInstance").invoke(null);
        inject = manager.getMethod("injectInputEvent", InputEvent.class, int.class);
        for (int i = 0; i < pointers.length; i++) {
            pointers[i] = new MotionEvent.PointerProperties();
            pointers[i].id = i;
            pointers[i].toolType = MotionEvent.TOOL_TYPE_FINGER;
            coordinates[i] = new MotionEvent.PointerCoords();
            coordinates[i].pressure = 1;
            coordinates[i].size = .1f;
        }
    }

    private void send(int action, int count) throws ReflectiveOperationException {
        MotionEvent event = MotionEvent.obtain(downTime, SystemClock.uptimeMillis(), action, count,
            pointers, coordinates, 0, 0, 1, 1, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0);
        try {
            if (!Boolean.TRUE.equals(inject.invoke(input, event, WAIT_FOR_RESULT))) {
                throw new IllegalStateException("Android rejected action " + action);
            }
        } finally {
            event.recycle();
        }
    }

    private void moveAndLook(int moveX, int moveY, int lookX, int lookY, int forward, int turn)
        throws ReflectiveOperationException {
        coordinates[0].x = moveX;
        coordinates[0].y = moveY;
        coordinates[1].x = lookX;
        coordinates[1].y = lookY;
        send(MotionEvent.ACTION_DOWN, 1);
        boolean completed = false;
        try {
            SystemClock.sleep(85);
            send(MotionEvent.ACTION_POINTER_DOWN | (1 << MotionEvent.ACTION_POINTER_INDEX_SHIFT), 2);
            for (int step = 1; step <= 12; step++) {
                SystemClock.sleep(35);
                coordinates[0].y = moveY - forward * Math.min(step, 5) / 5f;
                coordinates[1].x = lookX + turn * step / 12f;
                send(MotionEvent.ACTION_MOVE, 2);
            }
            send(MotionEvent.ACTION_POINTER_UP | (1 << MotionEvent.ACTION_POINTER_INDEX_SHIFT), 2);
            send(MotionEvent.ACTION_UP, 1);
            completed = true;
        } finally {
            if (!completed) send(MotionEvent.ACTION_CANCEL, 1);
        }
    }

    public static void main(String[] args) throws ReflectiveOperationException {
        if (args.length != 6) throw new IllegalArgumentException("Expected move X/Y, look X/Y, forward and turn");
        new AndroidTwoFinger().moveAndLook(Integer.parseInt(args[0]), Integer.parseInt(args[1]),
            Integer.parseInt(args[2]), Integer.parseInt(args[3]), Integer.parseInt(args[4]), Integer.parseInt(args[5]));
        System.out.println("Android dispatched the two-finger move-and-look gesture.");
    }
}
