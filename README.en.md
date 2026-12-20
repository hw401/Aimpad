# Aimpad

[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

**Control your Windows desktop from the couch.** Point the left stick toward a button or move between links with the D-pad. One button handles clicks, context menus and dragging.

## Hold the D-pad to move through a row

On the [US Apple Store](https://www.apple.com/store), hold right to move from iPhone to AirPods. Hold left to go back. The D-pad supports eight directions and stays put when there’s no target ahead.

![The cursor snaps to each product in the US Apple Store as the D-pad changes direction](docs/media/dpad.en.gif)

## Steer freely, then snap to a button

On [Apple’s US homepage](https://www.apple.com/), push the left stick toward “Learn more” and then “Shop iPhone.” The cursor glides onto each button as it approaches and moves freely over empty space. A white outline keeps the ring visible against dark backgrounds.

![The cursor snaps to the two iPhone buttons and moves freely beyond them](docs/media/snap.en.gif)

You can tap to click mid-glide. Aimpad lands on the target before clicking.

*Windows screen recordings with simulated controller input, slowed down for clarity. The input indicator appears only in the demos.*

## Get started

Use **Windows 10 or 11 x64** with an **Xbox / XInput** controller, **DualSense** or **DualSense Edge**. No additional controller mapping driver is required.

1. Install [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
2. Extract the entire [release archive](https://github.com/hw401/Magic-Joystick/releases) and run `Aimpad.exe`.
3. Connect the controller, release all buttons and triggers, and center the sticks. Finish or skip the five practice steps, then choose whether to start at sign-in.

The app interface is in Simplified Chinese. The tutorial uses a practice area, so your files stay untouched. You can also follow the keyboard hints or replay it under **概览 → 默认键位练习**.

<details>
<summary>Preview the tutorial and button settings</summary>

![First practice step](docs/media/tutorial.png)
![Four binding slots per action](docs/media/bindings.png)

</details>

**Switch between your controller and the keyboard or mouse at any time.** Pressing a key, moving the mouse, clicking or scrolling closes the text wheel and pauses scanning, snapping and controller mappings. Press a controller button, squeeze a trigger or move a stick beyond its dead zone to resume. Release any controls you were already holding before using them again. App filters still apply.

## Default controls

| Action | Xbox | DualSense |
| --- | --- | --- |
| Move and snap nearby | Left stick | Left stick |
| Snap by direction | D-pad | D-pad |
| Scroll vertically or horizontally | Right stick | Right stick |
| Click, hold for right-click, or drag | A, LT, RT | ✕, L2, R2 |
| Back (where supported) | B | ○ |
| Toggle snapping | Y | △ |
| Toggle Task View | LB, RB | L1, R1 |
| Toggle Windows Voice Typing (Win+H) | View | Create (Share) |
| Open the control panel | Menu | Options |

Every button mapped to left-click works the same way. **Tap and release** to click. **Hold still** for 480 ms to right-click once. To **drag**, hold the button and move the left stick before the long press fires. Release to drop.

## Text wheel

Off by default; enable it in **Input Settings**. Once enabled, focus a supported editable field with a controller connected to show the wheel near its top-right corner. Press A / ✕ to finish the first-use guide. Aim with the right stick and press it (R3 / RS) to type. Recenter to cancel. Use LB / RB or L1 / R1 to cycle through five pages of six symbols. Press Y / △ to tap Shift for Microsoft Pinyin, or click the left stick to toggle Caps Lock.

The D-pad or left stick moves the caret one step. X / □ deletes backward. LT / RT or L2 / R2 send up and down arrows for IME candidates. A / ✕ sends Space to confirm or insert a space. Behavior depends on the IME. B / ○ closes the wheel. Passwords, read-only fields and apps excluded from scanning are skipped. Some editors do not expose editability to Windows.

## Make it yours

- **Button settings (键位设置)** allow up to four buttons per action. Each button can belong to only one action. A conflict dialog shows the button and both actions. Choose **保留原有设定** to keep the original or **使用新设定** to move the button to the new action.
- **Navigation (导航设置)** lets you tune dead zones, snap distance, direction tolerance, long-press duration and inertia. Use Y / △ to turn snapping off temporarily.
- **App filters** match a process name or executable path. **Skip control scanning** keeps controller input active without scanning or snapping to the app’s controls. **Disable controller mappings** pauses all scanning, snapping and controller mappings while the app has focus or is fullscreen on any monitor. Add the same entry to the other group to move it.
- **Game folders** apply the full pause by default. Aimpad finds libraries on first launch. Select **Refresh** after adding or moving a library. Manually added folders stay on the list.
- **App settings (应用设置)** control startup and tray behavior. By default, closing the window keeps the app running. Double-click the tray icon to restore it or right-click to quit. Settings are saved to `%LOCALAPPDATA%\Aimpad\settings.json`.

## Troubleshooting

**Can't click in Task Manager?** Windows may restrict input if Task Manager has higher privileges. Open the panel with Menu / Options and choose **应用设置 → 以管理员身份重启**, or use the tray menu. Approve the Windows prompt manually. Elevation applies to this session only. The controller cannot operate the UAC secure desktop.

**No snap targets?** Aimpad uses Windows UI Automation to find controls in the active window, desktop icons and taskbars across monitors. Some games, canvases and webpages expose no controls. Use the left stick to move freely and check the snap toggle and app filters.

**Missing or duplicate input?** Check desktop mappings in Steam Input or DS4Windows, hidden devices in HidHide and the preferred controller in navigation settings. Release all controls after reconnecting. Hardware and Bluetooth driver coverage is still incomplete.
