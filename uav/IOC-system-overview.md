# Tổng quan vận hành hệ thống IOC cho UAV Q20N

> **LƯU Ý QUAN TRỌNG**
>
> Đây là tài liệu tham khảo ban đầu, được tổng hợp và suy luận từ kịch bản demo chưa hoàn thiện. Hiện chưa có specification, API contract, SDK documentation hoặc Interface Control Document chính thức từ United Aircraft.
>
> Các kiến trúc, luồng xử lý, trạng thái, tên lệnh, payload và giao thức trong tài liệu chỉ mang tính định hướng. Không sử dụng chúng làm căn cứ triển khai tích hợp chính thức hoặc nghiệm thu hệ thống cho đến khi được đối chiếu và xác nhận bằng tài liệu kỹ thuật thực tế do United Aircraft cung cấp.

## 1. Mục đích tài liệu

Tài liệu này tổng hợp cách hệ thống IOC dự kiến vận hành dựa trên kịch bản demo UAV Q20N, Trạm Dock Q20, bộ điều khiển MQ20 và hệ thống của United Aircraft (UA).

Đây là tài liệu định hướng ban đầu để:

- Hiểu đúng phạm vi phần mềm IOC cần xây dựng.
- Phân định trách nhiệm giữa IOC và hệ thống của UA.
- Xác định các luồng dữ liệu và trạng thái cần quản lý.
- Chuẩn bị danh sách API, SDK và tài liệu kỹ thuật cần yêu cầu UA cung cấp.

Nguồn tham khảo nội bộ: `Kich_ban_Demo_UAV_United_Aircraft-v2.docx`.

## 2. Kết luận cốt lõi

IOC không trực tiếp điều khiển động cơ, giữ thăng bằng hoặc xử lý thuật toán bay của UAV. Các công việc thời gian thực và liên quan trực tiếp tới phần cứng do Flight Controller, controller của Dock và hệ thống UA thực hiện.

Phần mềm IOC là lớp điều phối và giám sát phía trên, chịu trách nhiệm:

- Xác thực và phân quyền người sử dụng.
- Kiểm tra điều kiện nghiệp vụ trước khi gửi lệnh.
- Tạo request đúng theo hợp đồng API của UA.
- Gửi lệnh tới UA và theo dõi kết quả.
- Nhận telemetry, event, trạng thái thiết bị và video từ UA.
- Hiển thị trung thực trạng thái thực tế của UAV và Dock.
- Quản lý quyền điều khiển giữa IOC và MQ20.
- Lưu lịch sử lệnh, dữ liệu chuyến bay và audit log.

Luồng tổng quát:

```text
Người dùng thao tác trên IOC
        ↓
Xác thực và kiểm tra quyền
        ↓
Kiểm tra điều kiện nghiệp vụ/an toàn
        ↓
Tạo Command ID và lưu audit log
        ↓
Gọi API/SDK của UA
        ↓
Nhận ACK hoặc lỗi tiếp nhận
        ↓
Nhận event/telemetry từ UA
        ↓
Cập nhật trạng thái thực tế và giao diện IOC
```

### 2.1 Giả định vận hành đang dùng cho bản MVP

Để tối giản phạm vi trong khi chưa có specification chính thức, bản MVP hiện sử dụng mô hình vòng khép kín:

```text
Home Dock của UAV
        ↓
Cất cánh
        ↓
Bay lần lượt qua các waypoint của mission
        ↓
Hoàn thành waypoint cuối
        ↓
Tự động quay về đúng Home Dock ban đầu
        ↓
Hạ cánh, docking và sạc
```

- Không mô hình hóa trạm trung chuyển hoặc chuyến bay từ Dock này sang Dock khác.
- Mỗi UAV ghép cặp cố định với đúng một Home Dock; mỗi Dock phục vụ đúng một UAV.
- Không cần bài toán phân bổ hoặc tranh chấp Dock giữa các UAV trong phạm vi MVP.
- `RTH` luôn trỏ về Home Dock của chính UAV.
- Waypoint mô tả đường bay nhiệm vụ, không thay đổi quan hệ UAV–Dock.
- IOC không tự suy luận đã hoàn thành docking/sạc; các trạng thái này vẫn phải đến từ event/telemetry của UA.

Giả định trên cần được xác nhận lại khi UA cung cấp tài liệu kỹ thuật chính thức.

## 3. Các thành phần chính

### 3.1 UAV Q20N

UAV dự kiến có các thành phần:

- Flight Controller/Autopilot: giữ thăng bằng, điều khiển động cơ, định vị và thực hiện đường bay.
- GNSS/RTK: cung cấp tọa độ và trạng thái định vị.
- Companion Computer: xử lý kết nối, camera hoặc AI tùy cấu hình của UA.
- Cụm camera/gimbal: Wide, Tele, IR và Laser Rangefinder.
- Hệ thống truyền thông: liên kết radio, 4G/5G hoặc các kết nối khác do UA cung cấp.

IOC không tham gia vào vòng điều khiển thời gian thực của Flight Controller.

### 3.2 Trạm Dock Q20

Dock có controller riêng để thực hiện các thao tác vật lý:

- Mở và đóng cửa.
- Nâng và hạ sàn.
- Kết nối và ngắt sạc.
- Đo nhiệt độ, độ ẩm, gió, mưa và các thông số môi trường.
- Xác nhận UAV đã ở đúng vị trí.
- Báo lỗi cơ khí, điện hoặc môi trường.

IOC gửi yêu cầu cấp cao như `PrepareLaunch` hoặc `StartCharging`; controller của Dock chịu trách nhiệm thực hiện trình tự cơ khí an toàn.

### 3.3 Bộ điều khiển MQ20

MQ20 là bộ điều khiển cầm tay tại hiện trường dành cho Q20N. Theo kịch bản demo, MQ20 có:

- Màn hình cảm ứng 8 inch, độ phân giải 1080p.
- Khả năng hiển thị camera FPV và camera tải chính.
- Kết nối điều khiển UAV tại hiện trường.
- Pin tích hợp và pin rời có thể thay nóng.
- Cổng HDMI xuất hình ảnh.

MQ20 được dùng để bay thử, xử lý khẩn cấp hoặc tiếp quản quyền điều khiển từ IOC.

### 3.4 Device Gateway/UA Adapter

Gateway là lớp chuyển đổi giữa IOC và giao thức của UA:

```text
IOC Core → IAircraftAdapter → UaAircraftAdapter → API/SDK/Giao thức UA
```

Gateway giúp phần nghiệp vụ IOC không phụ thuộc trực tiếp vào message hoặc SDK cụ thể của Q20N. Nếu sau này thay UAV hoặc nhà cung cấp, có thể viết adapter khác mà không phải sửa toàn bộ hệ thống.

### 3.5 IOC Backend và giao diện IOC

IOC Backend quản lý người dùng, nhiệm vụ, lệnh, trạng thái và lịch sử. Giao diện IOC hiển thị bản đồ, UAV, Dock, video, telemetry, cảnh báo và các thao tác điều khiển được phép.

## 4. Phân định trách nhiệm

| IOC | Hệ thống UA |
|---|---|
| Xác thực và phân quyền người dùng | Điều khiển UAV và Dock vật lý |
| Kiểm tra request và điều kiện nghiệp vụ | Kiểm tra điều kiện kỹ thuật cấp thiết bị |
| Gọi đúng API với đúng tham số | Thực hiện Takeoff, Land, RTH và mission |
| Chống gửi trùng lệnh | Điều khiển Autopilot và cơ cấu Dock |
| Nhận và xử lý response/event | Trả trạng thái, telemetry và mã lỗi |
| Hiển thị đúng trạng thái nhận được | Bảo đảm failsafe cấp thiết bị |
| Lưu audit log và lịch sử | Xử lý lỗi phần cứng |
| Quản lý quyền thao tác trong IOC | Cung cấp cơ chế phối hợp IOC và MQ20 |

Nguyên tắc trách nhiệm:

> IOC chịu trách nhiệm gửi đúng lệnh, không gửi trùng, nhận đúng dữ liệu, diễn giải đúng trạng thái và trình bày trung thực cho người vận hành. UA chịu trách nhiệm thực thi lệnh trên thiết bị, an toàn bay cấp thiết bị và tính đúng đắn của dữ liệu gốc.

Ví dụ:

```text
IOC gọi đúng API Takeoff
→ UA trả Accepted
→ UAV không cất cánh vì lỗi động cơ
→ UA trả TakeoffFailed: MotorError
```

Trong trường hợp này, lỗi động cơ thuộc phạm vi UA. IOC làm đúng nếu hiển thị rõ lệnh cất cánh thất bại và lưu lại mã lỗi. IOC làm sai nếu hiển thị UAV đã cất cánh chỉ vì request HTTP thành công.

## 5. Các luồng giao tiếp với UA

Hệ thống phải giao tiếp hai chiều:

```text
IOC ── command ───────────────► UA
IOC ◄── telemetry/event/status ─ UA
```

### 5.1 Command API

Các lệnh dự kiến gồm:

- Upload, Start, Pause, Resume hoặc Abort mission.
- Arm, Takeoff, Land và Return-to-Home.
- Fly-to-point.
- Điều khiển gimbal, zoom và chuyển camera.
- Điều khiển hoặc yêu cầu trạng thái Dock.
- Chuyển quyền điều khiển giữa IOC và MQ20.

Command có lưu lượng nhỏ nhưng yêu cầu độ tin cậy và khả năng truy vết cao.

### 5.2 Telemetry

Telemetry dự kiến gồm:

- Tọa độ, độ cao và hướng bay.
- Vận tốc ngang, vận tốc lên/xuống.
- Điện áp, phần trăm và trạng thái pin.
- Flight mode, trạng thái arm và trạng thái in-air.
- Trạng thái GPS/RTK và số vệ tinh.
- Chất lượng kết nối.
- Trạng thái camera/gimbal.
- Trạng thái Dock, cửa, sàn nâng và sạc.
- Thông số môi trường và cảnh báo thiết bị.

### 5.3 Command event/status

UA cần cung cấp thông tin về vòng đời lệnh:

- Lệnh đã được nhận hay chưa.
- Lệnh được chấp nhận hay từ chối.
- Lệnh đang được thực hiện hay đã kết thúc.
- Lệnh thất bại với mã lỗi nào.

### 5.4 Video và AI event

Video nên đi qua luồng riêng, ví dụ RTSP, SRT hoặc WebRTC. Backend nghiệp vụ không nên truyền lại từng frame video.

AI event dự kiến gồm:

- Loại đối tượng hoặc sự kiện.
- Bounding box.
- Confidence score.
- Snapshot.
- Thời gian phát hiện.
- Tọa độ và thông tin liên quan tới UAV/camera.

### 5.5 Các hình thức API có thể được UA cung cấp

| Nhu cầu | Giao thức có thể sử dụng |
|---|---|
| Gửi lệnh | REST, gRPC, SDK hoặc MAVLink |
| Telemetry liên tục | WebSocket, MQTT, gRPC stream hoặc MAVLink |
| Command event | WebSocket, MQTT, webhook hoặc polling REST |
| Video | RTSP, SRT hoặc WebRTC |
| Lịch sử và báo cáo | REST API |

Giao thức thực tế phải được xác nhận bằng tài liệu chính thức từ UA.

## 6. Quản lý trạng thái đúng cách

IOC cần quản lý riêng trạng thái request/lệnh và trạng thái vật lý của UAV.

### 6.1 Trạng thái request/lệnh

Ví dụ vòng đời một lệnh:

```text
Created
→ Sending
→ Accepted
→ Executing
→ Completed
```

Các nhánh lỗi:

```text
Rejected
Failed
TimedOut
Unknown
```

### 6.2 Trạng thái thực tế của UAV

Ví dụ:

```text
Disconnected
→ Standby
→ Preflight
→ Armed
→ TakingOff
→ Mission
→ Holding
→ Returning
→ Landing
→ Docked
→ Charging
```

UAV có thể chuyển sang `Warning`, `Emergency` hoặc `Fault` từ nhiều trạng thái khác nhau.

### 6.3 Ý nghĩa của HTTP status

HTTP status chỉ phản ánh việc giao tiếp với API:

- `400`: request của IOC sai.
- `401/403`: không có quyền.
- `409`: xung đột trạng thái hoặc quyền điều khiển.
- `202`: UA đã tiếp nhận request để xử lý.
- `500`: hệ thống UA gặp lỗi.
- Timeout: chưa xác định UA có nhận request hay không.

HTTP `200` hoặc `202` không tự động có nghĩa UAV đã thực hiện xong hành động.

### 6.4 Nguồn xác nhận kết quả

Mô hình ưu tiên:

```text
HTTP response → request có được tiếp nhận không
Command event → lệnh cụ thể thành công hay thất bại
Telemetry     → trạng thái thực tế hiện tại của UAV
```

Ví dụ với Takeoff:

```text
HTTP 202
→ Command = Accepted
→ UAV = Grounded

UA gửi event/telemetry
→ UAV = Armed
→ UAV = TakingOff
→ UAV = InAir

UA gửi CommandCompleted cho Command ID tương ứng
→ Command = Completed
```

Lý tưởng nhất UA trả event có `commandId`:

```json
{
  "commandId": "cmd-123",
  "vehicleId": "Q20N-01",
  "command": "TAKEOFF",
  "status": "COMPLETED",
  "timestamp": "2026-11-10T10:00:00Z"
}
```

Telemetry xác nhận trạng thái vật lý:

```json
{
  "vehicleId": "Q20N-01",
  "flightState": "IN_AIR",
  "armed": true,
  "altitudeMeters": 20.5,
  "timestamp": "2026-11-10T10:00:01Z"
}
```

Nếu UA không cung cấp command event, IOC có thể suy ra kết quả từ telemetry theo quy tắc đã thống nhất. Ví dụ Takeoff hoàn thành khi `armed = true`, `inAir = true` và độ cao vượt ngưỡng. Cách này cần timeout và không được tự động retry khi chưa biết UA đã nhận lệnh hay chưa.

## 7. Cách một nhiệm vụ vận hành

### 7.1 Khởi động và kết nối

1. UAV, Dock và Gateway kết nối mạng.
2. Các thiết bị gửi heartbeat.
3. Gateway nhận dạng thiết bị và báo online.
4. IOC lấy trạng thái hiện tại từ UA.
5. IOC chỉ cho phép thao tác khi đủ điều kiện.

IOC phải phân biệt:

- Offline.
- Online nhưng chưa sẵn sàng.
- Sẵn sàng hoạt động.

### 7.2 Kiểm tra trước chuyến bay

IOC hoặc UA kiểm tra theo phạm vi đã thỏa thuận:

- UAV đang ở đúng vị trí.
- Pin đủ mức yêu cầu.
- RTK/GPS đạt điều kiện.
- Home Point đã được xác định.
- Dock không có lỗi.
- Thời tiết nằm trong giới hạn.
- Mission đã được phê duyệt.
- Người dùng có quyền.
- MQ20 không đang giữ quyền điều khiển.

### 7.3 Tạo và phê duyệt mission

Mission gồm các waypoint và hành động tại từng waypoint:

- Tọa độ và độ cao.
- Tốc độ.
- Hướng UAV hoặc gimbal.
- Mức zoom hoặc camera cần sử dụng.
- Hover, chụp ảnh hoặc kích hoạt AI.

Trong MVP, cần tách **định nghĩa tuyến tuần tra** khỏi **một lần thực thi mission**:

```text
Mission Planner:
Draft → Active (được set làm tuyến cố định)
             │
             └── khi set tuyến khác → Inactive

Device Operations:
Active route → Start Mission → Mission run
```

- Mission Planner chỉ tạo, kiểm tra, lưu và set tuyến cố định; không phát lệnh cất cánh.
- Mỗi UAV chỉ có một tuyến `Active` tại một thời điểm.
- `Start Mission` nằm trong màn hình điều khiển thiết bị và sử dụng tuyến `Active` của UAV.
- `TAKEOFF` độc lập được giữ riêng cho kiểm thử/bảo trì hoặc điều khiển trực tiếp, không thay thế `Start Mission`.
- Khi có API UA thật, thao tác `Set` có thể bao gồm đồng bộ/upload route xuống hệ thống UA, nhưng không đồng nghĩa với bắt đầu bay.

### 7.4 Cất cánh

1. Người dùng chọn `Start Mission` tại màn hình điều khiển UAV; `TAKEOFF` độc lập là thao tác riêng.
2. IOC kiểm tra quyền và điều kiện.
3. IOC tạo Command ID và lưu audit log.
4. Gateway gọi API UA.
5. UA phối hợp UAV và Dock.
6. IOC nhận ACK, command event và telemetry.
7. IOC chỉ hiển thị UAV đã cất cánh khi dữ liệu UA xác nhận.

### 7.5 Bay tự động

Autopilot tự thực hiện waypoint. IOC:

- Hiển thị vị trí và quỹ đạo.
- Theo dõi mission progress.
- Hiển thị telemetry và video.
- Nhận cảnh báo AI.
- Cho phép Pause, Resume, Fly-to-point hoặc RTH nếu người dùng có quyền.

### 7.6 Can thiệp và chuyển quyền

IOC và MQ20 không được đồng thời phát lệnh điều khiển xung đột. Cần có cơ chế control ownership:

```text
IOC owns control
        │
        ├── Handover accepted ──► MQ20 owns control
        │
        ◄── Handover accepted ───┘
```

Hệ thống cần lưu:

- Bên đang giữ quyền.
- Người hoặc thiết bị được cấp quyền.
- Thời điểm cấp quyền.
- Thời hạn quyền nếu có.
- Lịch sử handover/takeover.

### 7.7 Mất kết nối hoặc lỗi

Failsafe quan trọng phải chạy trên UAV hoặc hệ thống UA, không phụ thuộc vào trình duyệt IOC.

Ví dụ:

- Mất IOC nhưng MQ20 còn kết nối: MQ20 có thể tiếp quản theo quy tắc UA.
- Mất đường truyền chính: UA chuyển sang 4G/5G nếu được hỗ trợ.
- Mất toàn bộ liên lạc: UAV Hover hoặc RTH theo cấu hình.
- Pin thấp: UAV tự RTH.
- Mất RTK: UAV chuyển chế độ an toàn theo cấu hình của UA.

IOC chịu trách nhiệm hiển thị và lưu lại diễn biến; UA chịu trách nhiệm xử lý bay an toàn cấp thiết bị.

### 7.8 Hạ cánh và sạc

1. UAV quay về Dock.
2. Dock xác nhận sẵn sàng nhận UAV.
3. UAV tiếp cận và hạ cánh.
4. UA xác nhận UAV đã ở đúng vị trí.
5. UAV disarm.
6. Dock hạ sàn, đóng cửa và kết nối sạc.
7. IOC nhận trạng thái `Docked` và `Charging` từ UA.

IOC không được hiển thị hạ cánh/sạc thành công chỉ dựa trên việc đã gửi lệnh.

### 7.9 Hậu kiểm

IOC tập hợp:

- Mission đã lập và quỹ đạo thực tế.
- Telemetry lịch sử.
- Video và snapshot.
- Command và command event.
- AI event.
- Lỗi thiết bị.
- Mức tiêu hao pin.
- Người hoặc thiết bị giữ quyền điều khiển tại từng thời điểm.

## 8. Kiểm soát dữ liệu UA gửi về

IOC cần kiểm tra:

- Message có đúng schema không.
- `vehicleId`, `dockId` và `commandId` có hợp lệ không.
- Message có bị gửi trùng không.
- Dữ liệu có đến sai thứ tự không.
- Timestamp có quá cũ không.
- Đơn vị là mét, feet, m/s hay km/h.
- Tọa độ sử dụng WGS84 hay hệ khác.
- Trạng thái mới có hợp lệ so với trạng thái trước không.
- Dữ liệu có đến từ kết nối đã xác thực không.

Không nên chấp nhận tùy ý chuyển trạng thái bất hợp lý, ví dụ:

```text
Charging → Flying
```

nếu không có các trạng thái trung gian và dữ liệu xác nhận phù hợp.

Khi mất kết nối rồi kết nối lại, IOC phải truy vấn snapshot trạng thái hiện tại từ UA trước khi tiếp tục xử lý event mới.

## 9. Các trường hợp biên cần xử lý

- Request timeout nhưng UA thực tế đã nhận lệnh.
- Người dùng bấm một lệnh nhiều lần.
- UA gửi cùng một event nhiều lần.
- Telemetry đến chậm hoặc sai thứ tự.
- IOC restart khi command đang thực hiện.
- UAV đổi trạng thái trong thời gian IOC mất kết nối.
- IOC và MQ20 cùng yêu cầu quyền điều khiển.
- Command được chấp nhận nhưng thiết bị thực hiện thất bại.
- UAV đã hoàn thành thao tác nhưng command event bị mất.
- Video mất nhưng telemetry và command vẫn hoạt động.

Mỗi command nên có:

- Command ID duy nhất.
- Idempotency key nếu UA hỗ trợ.
- Vehicle ID hoặc Dock ID đích.
- Người phát lệnh.
- Thời gian tạo và gửi.
- Request payload.
- Response/ACK.
- Trạng thái hiện tại.
- Mã lỗi và mô tả lỗi.
- Correlation ID dùng xuyên suốt các service.

## 10. Các chức năng IOC tối thiểu

### 10.1 Quản lý người dùng và quyền

- Đăng nhập.
- Role-based access control.
- Phân quyền xem, tạo mission, phê duyệt và điều khiển.
- Audit thao tác người dùng.

### 10.2 Quản lý thiết bị

- Danh sách UAV, Dock và payload.
- Trạng thái online/offline/ready/fault.
- Thông tin phiên bản và cấu hình do UA cung cấp.

### 10.3 Mission

- Tạo và sửa waypoint.
- Kiểm tra dữ liệu mission.
- Phê duyệt và upload.
- Start, Pause, Resume, Abort và RTH.
- Theo dõi tiến độ.

### 10.4 Giám sát thời gian thực

- Bản đồ 2D/3D.
- Telemetry.
- Video.
- Trạng thái UAV và Dock.
- Cảnh báo và AI event.

### 10.5 Command management

- Tạo Command ID.
- Gửi lệnh qua UA Adapter.
- Theo dõi ACK, event và timeout.
- Chống gửi trùng.
- Hiển thị rõ `Accepted`, `Executing`, `Completed`, `Failed` và `Unknown`.

### 10.6 Hậu kiểm

- Lịch sử nhiệm vụ.
- Audit log.
- Replay video và quỹ đạo.
- Báo cáo và xuất dữ liệu.

## 11. Kiến trúc công nghệ định hướng

Kiến trúc ban đầu có thể là modular monolith, chưa cần microservices hoặc Kubernetes.

```text
React/TypeScript/CesiumJS
           │
     REST + SignalR
           │
    ASP.NET Core IOC
     ├── Identity/RBAC
     ├── Mission
     ├── Command
     ├── Telemetry
     ├── Device State
     ├── Audit
     └── UA Adapter
           │
     API/SDK của UA
```

Định hướng công nghệ:

- Frontend: React, TypeScript và CesiumJS.
- Backend: ASP.NET Core.
- Realtime tới giao diện: SignalR/WebSocket.
- Database: PostgreSQL và PostGIS.
- Video: Media server riêng, ví dụ MediaMTX hoặc GStreamer.
- Video/archive: object storage tương thích S3 nếu cần.
- Message broker: chỉ bổ sung khi quy mô hoặc kiến trúc thực tế yêu cầu.

## 12. Thông tin phải yêu cầu UA cung cấp

### 12.1 API và giao thức

- UA có API/SDK dành cho hệ thống bên thứ ba không?
- Q20N và Dock sử dụng MAVLink hay giao thức riêng?
- Có REST, gRPC, WebSocket hoặc MQTT không?
- Có tài liệu OpenAPI, Protobuf, message schema hoặc SDK sample không?

### 12.2 Command

- Danh sách command và tham số.
- Response của từng command.
- Command có `commandId` không?
- Có idempotency key không?
- Có event thông báo kết quả command không?
- Timeout và retry được quy định thế nào?
- Danh sách error code.

### 12.3 Telemetry và trạng thái

- Danh sách trường telemetry.
- Tần suất cập nhật.
- Đơn vị và hệ tọa độ.
- State machine chính thức của UAV và Dock.
- Cách lấy snapshot trạng thái sau khi reconnect.
- Cơ chế heartbeat và phát hiện offline.

### 12.4 Video và AI

- Video sử dụng RTSP, SRT, WebRTC hay giao thức riêng?
- Codec, độ phân giải và số lượng luồng.
- Cách xác thực video stream.
- AI event được cung cấp bằng giao thức nào?
- Event có timestamp, tọa độ, snapshot và confidence không?

### 12.5 MQ20 và quyền điều khiển

- API xác định bên đang giữ quyền điều khiển.
- Quy trình request/release/handover/takeover.
- Trường hợp mất kết nối của bên đang giữ quyền.
- Quy tắc ưu tiên giữa IOC, MQ20 và failsafe.

### 12.6 Môi trường phát triển

- Có sandbox hoặc simulator không?
- Có thể test mà không cần UAV thật không?
- Có bộ dữ liệu telemetry/video mẫu không?
- Có tài khoản và certificate development không?
- Có giới hạn rate limit hoặc số lượng UAV không?

## 13. Cách bắt đầu triển khai

Không nên bắt đầu bằng UAV thật. Nên xây một simulator đáp ứng cùng interface với UA Adapter:

```text
IAircraftAdapter
├── SimulatorAircraftAdapter
└── UaAircraftAdapter
```

Simulator nên mô phỏng:

- UAV di chuyển qua waypoint.
- Pin giảm theo thời gian.
- Telemetry phát định kỳ.
- Command có ACK, delay, timeout và failure.
- Trạng thái Dock.
- Mất kết nối, GPS yếu, pin thấp và lỗi Dock.
- Video bằng file mẫu hoặc stream giả.

Lộ trình đề xuất:

1. Chốt Interface Control Document với UA.
2. Định nghĩa model và state machine nội bộ.
3. Viết Simulator Adapter.
4. Xây màn hình giám sát read-only.
5. Xây command pipeline và audit log.
6. Kiểm thử lỗi, timeout, duplicate và reconnect.
7. Viết UA Adapter theo tài liệu chính thức.
8. Kiểm thử Hardware-in-the-Loop với thiết bị UA.

## 14. Tiêu chí để IOC được xem là thực hiện đúng trách nhiệm

IOC được xem là làm đúng khi:

- Request gửi sang UA đúng hợp đồng API.
- Không tự động gửi trùng command không an toàn.
- Mọi command có thể truy vết tới người phát lệnh.
- HTTP response, command status và vehicle state được phân biệt rõ.
- Giao diện chỉ hiển thị trạng thái thực tế dựa trên dữ liệu UA.
- Event và telemetry được kiểm tra schema, timestamp và identity.
- Mất kết nối được hiển thị rõ, không giữ dữ liệu cũ như dữ liệu live.
- Reconnect có bước đồng bộ lại snapshot trạng thái.
- Lỗi UA được lưu và hiển thị đúng, không bị chuyển thành trạng thái thành công.
- Quyền điều khiển IOC/MQ20 không bị xung đột.

## 15. Những điểm chưa được xác định trong kịch bản hiện tại

- Giao thức chính thức giữa IOC và UA.
- API và state machine chính thức của Q20N/Dock.
- Cách xác nhận command hoàn thành.
- Cơ chế handover với MQ20.
- Giao thức và codec video.
- Schema của AI event.
- Cơ chế authentication và certificate.
- Quy mô số UAV/Dock cần quản lý đồng thời.
- Tần suất telemetry và yêu cầu lưu trữ.
- Cách vận hành khi mất mạng hoặc hệ thống IOC restart.

Các nội dung này cần được bổ sung thành tài liệu giao diện tích hợp trước khi chốt thiết kế chi tiết hoặc triển khai UA Adapter.
