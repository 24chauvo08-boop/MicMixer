# MicMixer

Ứng dụng bàn trộn âm thanh gọn nhẹ cho Windows 10 (2004+) và Windows 11, cho phép **thu riêng âm thanh của một ứng dụng bất kỳ** (ví dụ YouTube trên trình duyệt, Spotify, VLC, game...) rồi **trộn cùng giọng nói từ Micro thật** và phát vào **Micro ảo** để người đang đàm thoại (Discord, Zalo, Messenger, Google Meet, Zoom...) nghe được cả nhạc lẫn giọng của bạn — trong khi bạn vẫn nghe nhạc bình thường qua loa hoặc tai nghe.

- **Tải bản chạy ngay (`.exe` độc lập, không cần cài đặt):** [Releases mới nhất](https://github.com/24chauvo08-boop/MicMixer/releases/latest)

---

## Tính năng chính

- **Thu riêng theo từng ứng dụng (WASAPI Process Loopback):** Chỉ lấy âm thanh của ứng dụng bạn chọn (hỗ trợ chọn một hoặc nhiều ứng dụng cùng lúc, hoặc chế độ toàn bộ âm thanh máy), không làm mất tiếng trên loa/tai nghe của bạn và tránh vọng tiếng người đối thoại.
- **Trộn trực tiếp độ trễ thấp:** Trộn âm thanh ứng dụng + Micro thật theo thời gian thực với bộ đệm chống trôi xung nhịp (ring buffer) và bộ giới hạn mềm (soft-clip limiter) chống rè tiếng.
- **Bàn trộn trực quan:** Cần gạt âm lượng (0%–200%) kèm chỉ số dB, phím tắt tiếng nhanh (`M`) cho từng kênh, thanh đo LED chia vạch giữ đỉnh (peak-hold) và đồng hồ stereo `L / R` đầu ra tổng.
- **Xử lý âm thanh & Auto-Tune thời gian thực:**
  - **Auto-Tune & Giả giọng nữ (TD-PSOLA tách Cao độ / Formant):** Nhận diện cao độ bằng thuật toán YIN, chỉnh nốt theo 12 tông (Key) và 7 âm giai (Chromatic, Major, Minor, Harmonic Minor, Pentatonic, Blues), tách riêng **Dịch tông (Transpose)** với **Âm sắc vòm họng (Formant)** cùng EQ định hình chất giọng nữ để giữ giọng tự nhiên, không bị ré sóc chuột. Có sẵn các chế độ nhanh (`Tự nhiên`, `Pop / Hát`, `Rap / Robot`, `Giọng nữ`, `Nữ ngọt`, `Giọng trầm`) và thanh đo cao độ trực tiếp.
  - **Nghe thử giọng thực (Live Voice Monitor):** Phát lại trực tiếp giọng sau khi xử lý ra tai nghe/loa thật ở độ trễ thấp (`20 ms`) kèm thanh âm lượng riêng (`Loa thử`), dùng được cả trước và trong khi phát vào Mic ảo.
  - **Tự giảm nhạc khi nói (Auto-Ducking):** Tự hạ nhạc khi bạn cất tiếng nói và tăng lại khi bạn dừng.
  - **Lọc tạp âm nền (Noise Gate):** Tự ngắt tiếng quạt / tiếng nền nhẹ khi bạn im lặng.
  - **Gộp mic mono:** Đảm bảo micro 1 kênh (tai nghe, soundcard) luôn phát đều cả 2 tai.
- **Kiểm tra Mic ảo tích hợp:** Nút `Kiểm tra mic ảo` tự phát tín hiệu thử ngắn để xác minh micro ảo có nhận tín hiệu thông suốt hay không.
- **Gọn sạch:** Chỉ 1 file `MicMixer.exe`, không sinh file rác trong thư mục chạy (cấu hình lưu trong Windows Registry `HKCU\Software\MicMixer`).

---

## Yêu cầu hệ thống & Cài đặt Micro ảo (Bắt buộc 1 trong 2)

Do cơ chế bảo mật của Windows 10/11, một file `.exe` độc lập không thể tự tạo thiết bị Micro ảo ở nhân hệ điều hành nếu không có driver đã được Microsoft ký số. Vì vậy, máy cần cài sẵn **một trong hai** giải pháp dưới đây (chỉ cần cài 1 lần duy nhất):

### Cách 1: VB-Cable (Khuyên dùng — nhẹ, miễn phí, không chạy nền)

- **Trang tải chính thức:** [https://vb-audio.com/Cable/](https://vb-audio.com/Cable/)

**Các bước cài đặt:**
1. Truy cập [https://vb-audio.com/Cable/](https://vb-audio.com/Cable/) và bấm nút **Download** cho Windows để tải gói `VBCABLE_Driver_Pack*.zip`.
2. **Giải nén toàn bộ** file `.zip` ra một thư mục (không chạy trực tiếp bên trong file nén).
3. Nhấp chuột phải vào **`VBCABLE_Setup_x64.exe`** → chọn **Run as administrator**.
4. Bấm **Install Driver** và chờ hoàn tất.
5. **Khởi động lại máy tính** (bắt buộc để Windows nhận thiết bị mới).
6. *(Lưu ý sau khi khởi động lại)* Mở **Settings → System → Sound** (hoặc `mmsys.cpl`) để đảm bảo **Output (Loa/Tai nghe mặc định)** của Windows vẫn là tai nghe/loa thật của bạn — không bị đổi sang `CABLE Input`.

> Khi mở `MicMixer.exe`, ứng dụng sẽ tự ưu tiên chọn **`CABLE Input (VB-Audio Virtual Cable)`** làm Đầu ra mic ảo. Trong Discord / Zalo / Messenger / Meet / Zoom, bạn chọn Micro là **`CABLE Output (VB-Audio Virtual Cable)`**.

---

### Cách 2: SteelSeries GG / Sonar (Nếu bạn đã dùng sẵn SteelSeries)

- **Trang tải chính thức:** [https://steelseries.com/gg](https://steelseries.com/gg)

**Các bước cài đặt:**
1. Truy cập [https://steelseries.com/gg](https://steelseries.com/gg), tải và cài đặt **SteelSeries GG**.
2. Mở SteelSeries GG và bật mục **Sonar** để Windows kích hoạt bộ thiết bị âm thanh ảo `SteelSeries Sonar Virtual Audio Device` (bao gồm `SteelSeries Sonar - Microphone`).
3. *(Lưu ý tránh lặp giọng)* Nếu bạn để `MicMixer` thu trực tiếp Micro thật của bạn và phát vào `SteelSeries Sonar - Microphone`, hãy **tắt hoặc không gán micro trong tab Mic của SteelSeries Sonar** (hoặc kéo thanh `Micro của bạn` trong MicMixer về `0%` nếu muốn để Sonar tự xử lý mic).

> Khi mở `MicMixer.exe`, ứng dụng sẽ tự nhận **`SteelSeries Sonar - Microphone (SteelSeries Sonar Virtual Audio Device)`** làm Đầu ra mic ảo. Trong app gọi điện, bạn chọn Micro là **`SteelSeries Sonar - Microphone (SteelSeries Sonar Virtual Audio Device)`**.

---

## Hướng dẫn sử dụng (Ví dụ phát nhạc YouTube khi đang gọi điện)

1. Tải **[MicMixer.exe](https://github.com/24chauvo08-boop/MicMixer/releases/latest)** và mở chạy (không cần cài đặt).
2. Mở YouTube trên Chrome/Edge (hoặc Spotify, VLC...) và phát nhạc như bình thường.
3. Ở cột **Nguồn âm thanh** bên trái:
   - Tích chọn trình duyệt / ứng dụng đang phát nhạc (ứng dụng đang có tiếng sẽ có chấm xanh ở bên phải).
   - Bạn vẫn nghe nhạc bình thường qua loa hoặc tai nghe của mình.
4. Ở mục **Định tuyến**:
   - **Micro đầu vào:** Chọn tai nghe hoặc micro thật của bạn để người kia vẫn nghe giọng bạn nói.
   - **Đầu ra mic ảo:** Chọn `CABLE Input (VB-Audio Virtual Cable)` (nếu dùng VB-Cable) hoặc `SteelSeries Sonar - Microphone` (nếu dùng SteelSeries GG).
   - Có thể bấm **Kiểm tra mic ảo** ở góc trên để kiểm tra nối vòng tín hiệu.
5. Bấm **Bắt đầu phát** và chỉnh âm lượng mong muốn trên **Bàn trộn**.
6. Trong **Discord / Zalo / Messenger / Zoom / Google Meet**, vào cài đặt âm thanh và chọn Micro đầu vào đúng tên thiết bị mic ảo hiển thị ở dòng gợi ý bên dưới mục Định tuyến (có nút **Sao chép tên**).

> **Mẹo chống vọng khi gọi điện trên trình duyệt web:** Nếu bạn gọi Google Meet hoặc Messenger trực tiếp trên trình duyệt, hãy mở nhạc YouTube ở một trình duyệt khác (ví dụ nghe nhạc trên Chrome, gọi điện trên Edge hoặc dùng app Discord/Zalo) để `MicMixer` chỉ tách riêng tiếng nhạc mà không thu lại giọng của người đang đàm thoại với bạn.

---

## Tự biên dịch từ mã nguồn

Yêu cầu: Windows 10/11 (x64), .NET Framework 4.8 (có sẵn trên Windows) và trình biên dịch C# Roslyn (Visual Studio 2022/2026 hoặc Visual Studio Build Tools).

Chạy PowerShell trong thư mục gốc của repo:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

File đầu ra `MicMixer.exe` sẽ được tạo ngay tại thư mục gốc.

---

## Giấy phép

Phát hành theo giấy phép [MIT](LICENSE).
