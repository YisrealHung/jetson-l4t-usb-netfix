# jetson-l4t-usb-netfix

解決 Windows 11 用 USB-C 連 NVIDIA Jetson（Orin / Xavier / Nano）L4T 模式時，`192.168.55.1` 間歇性斷線或 SSH 逾時的問題。

## 問題原因

Jetson 端的 `/opt/nvidia/l4t-usb-device-mode/nv-l4t-usb-device-mode-config.sh` 預設同時啟用 RNDIS（給 Windows）與 CDC NCM（原本給 macOS / Linux），並橋接在同一個 `l4tbr0` 上，DHCP 只配發單一 IP `192.168.55.100`（租期 15 秒）。

Windows 11 內建了 `UsbNcm` 驅動，接上線會同時出現兩張網卡：

- `Remote NDIS Compatible Device`（RNDIS）
- `UsbNcm Host Device`（CDC NCM）

兩張網卡會每隔約 15 秒互搶 `192.168.55.100` 並造成 ARP 衝突，導致連線時好時壞。比起直接改 Jetson 的 USB 設定檔（會觸發 Windows USB descriptor 快取問題，也會影響接 Mac/Linux），直接在 Windows 端停用 `UsbNcm Host Device` 最簡單且可逆。

## 使用方式

1. 從 [Releases](https://github.com/YisrealHung/jetson-l4t-usb-netfix/releases) 下載最新的 `JetsonL4TNetFix.exe`。
2. 將 Jetson 透過 USB-C 接到電腦並確認已開機進入系統。
3. 對 `JetsonL4TNetFix.exe` 按右鍵 -> **以系統管理員身分執行**。
4. 程式只會掃描 `USB\VID_0955` 的網卡：若偵測到 RNDIS 與 UsbNcm 同時啟用，會停用 `UsbNcm Host Device` 並保留 `Remote NDIS Compatible Device`，最後檢查 `192.168.55.1` 的 Ping 與 SSH port 22。

停用設定 Windows 會記住，之後重插或重開機通常不用再執行一次。

若之前連過別台 Jetson 或重刷過系統，SSH 時出現 `REMOTE HOST IDENTIFICATION HAS CHANGED!`，另外執行一次清除舊金鑰即可：

```powershell
ssh-keygen -R 192.168.55.1
```

## 參數

- `--scan-only` / `-s`：只掃描與測連線，不修改網卡
- `--no-pause`：執行完直接結束，不等待按鍵

## 自行編譯

Windows 10 / 11 內建 .NET Framework 4.x 編譯器（`csc.exe`），不需另外裝 SDK：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
