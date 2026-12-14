# MagicJoystick

[简体中文](README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md)

**Control your Windows desktop from the couch.** Point the left stick toward a button or move between links with the D-pad. One button handles clicks, context menus and dragging.

## Hold the D-pad to move through a row

On the [US Apple Store](https://www.apple.com/store), hold right to move from iPhone to AirPods. Hold left to go back. The D-pad supports eight directions and stays put when there’s no target ahead.

![The cursor snaps to each product in the US Apple Store as the D-pad changes direction](docs/media/dpad.en.gif)

## Steer freely, then snap to a button

On [Apple’s US homepage](https://www.apple.com/), push the left stick toward “Learn more” and then “Shop iPhone.” The cursor glides onto each button as it approaches and moves freely over empty space. A white outline keeps the ring visible against dark backgrounds.

![The cursor snaps to the two iPhone buttons and moves freely beyond them](docs/media/snap.en.gif)

You can tap to click mid-glide. MagicJoystick lands on the target before clicking.

*Windows screen recordings with simulated controller input, slowed down for clarity. The input indicator appears only in the demos.*

## Get started

Use **Windows 10 or 11 x64** with an **Xbox / XInput** controller, **DualSense** or **DualSense Edge**. No additional controller mapping driver is required.

1. Install [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
2. Extract the entire [release archive](https://github.com/hw401/Magic-Joystick/releases) and run `MagicJoystick.exe`.
3. Connect the controller, release all buttons and triggers, and center the sticks. Finish or skip the five practice steps, then choose whether to start at sign-in.

The app interface is in Simplified Chinese. The tutorial uses a practice area, so your files stay untouched. You can also follow the keyboard hints or replay it under **概览 → 默认键位练习**.

<details>
<summary>Preview the tutorial and button settings</summary>

![First practice step](docs/media/tutorial.png)
![Four binding slots per action](docs/media/bindings.png)

</details>

## Default controls

| Action | Xbox | DualSense |
| --- | --- | --- |
| Move and snap nearby | Left stick | Left stick |
| Snap by direction | D-pad | D-pad |
| Scroll vertically or horizontally | Right stick | Right stick |
| Click, hold for right-click, or drag | A, LT, RT | ✕, L2, R2 |
| Right-click immediately | B | ○ |
| Toggle snapping | Y | △ |
| Toggle Task View | LB, RB | L1, R1 |
| Open the control panel | Menu | Options |

Every button mapped to left-click works the same way. **Tap and release** to click. **Hold still** for 480 ms to right-click once. To **drag**, hold the button and move the left stick before the long press fires. Release to drop.

## Make it yours

- **Button settings (键位设置)** allow up to four buttons per action. Each button can belong to only one action. A conflict dialog shows the button and both actions. Choose **保留原有设定** to keep the original or **使用新设定** to move the button to the new action.
- **Navigation (导航设置)** lets you tune dead zones, snap distance, direction tolerance, long-press duration and inertia. Use Y / △ to turn snapping off temporarily.
- **App exclusions (应用白名单)** match process names, executables and game folders. Steam and steamwebhelper are excluded by default. Scanning and snapping pause while these apps are active. You can still move, click and scroll. Steam has its own switch.
- **App settings (应用设置)** control startup and tray behavior. By default, closing the window keeps the app running. Double-click the tray icon to restore it or right-click to quit. Settings are saved to `%LOCALAPPDATA%\MagicJoystick\settings.json`.

## Troubleshooting

**Can't click in Task Manager?** Windows may restrict input if Task Manager has higher privileges. Open the panel with Menu / Options and choose **应用设置 → 以管理员身份重启**, or use the tray menu. Approve the Windows prompt manually. Elevation applies to this session only. The controller cannot operate the UAC secure desktop.

**No snap targets?** MagicJoystick uses Windows UI Automation to find controls in the active window, desktop icons and taskbars across monitors. Some games, canvases and webpages expose no controls. Use the left stick to move freely and check the snap toggle and exclusions. There is no virtual keyboard or text entry.

**Missing or duplicate input?** Check desktop mappings in Steam Input or DS4Windows, hidden devices in HidHide and the preferred controller in navigation settings. Release all controls after reconnecting. Hardware and Bluetooth driver coverage is still incomplete.

## Build

Install the .NET 10 SDK on Windows x64 and run `.\build.ps1` from the project root. The output folder and ZIP archive are in `artifacts\`. See the [technical notes and diagnostics (Chinese)](docs/technical.md).
