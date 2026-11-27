# Đặc tả hệ thống IOC — hiện trạng triển khai

Ngày đối chiếu: **27/11/2026**. Phạm vi: mã nguồn hiện tại trong `ioc-system`, bao gồm các thay đổi chưa commit. Đây là đặc tả của bản demo đang chạy bằng simulator, chưa phải ICD giao tiếp với United Aircraft (UA) hoặc biên bản nghiệm thu thiết bị thật.

Tài liệu này là nơi mô tả nghiệp vụ và hợp đồng API IOC. [README](../README.md) hướng dẫn cài đặt, cấu hình và vận hành. Khi thay đổi nghiệp vụ, cập nhật mục tương ứng tại đây cùng code và test; không chép lại một đặc tả khác vào README.

## 1. Phạm vi và trạng thái

| Phân hệ | Đã triển khai | Giới hạn hiện tại |
|---|---|---|
| Tài khoản và phân quyền | Cookie, nhóm quyền, bootstrap Admin, thu hồi phiên | Chưa có tích hợp SSO hoặc phân vùng quyền theo từng tuyến/thiết bị |
| Thiết bị | Danh sách UAV/Dock, telemetry, sức khỏe, realtime | Catalog và hành vi bay dùng simulator; chưa kết nối UA |
| GIS và tuyến mẫu | Bản đồ 2D/3D, waypoint, gắn/gỡ tuyến, validation | Chưa tự sinh waypoint từ đường vẽ; 3D phục vụ quan sát |
| Thực thi mission | Start, snapshot, HOLD/RESUME, sửa điểm còn lại, RTH/LAND | Chưa có lịch tuần tra tự động hoặc chuyển quyền IOC–MQ20 |
| Kiểm tra khả năng bay | Pin, terrain, công trình, đường về, điểm đáp | Kiểm tra trên bản đồ/DEM; chưa thay thế cảm biến và failsafe của UAV thật |
| Cảnh báo | Tạo, cập nhật, phân loại, chuyển trạng thái, hiển thị GIS | Chưa có pipeline AI hoặc tiếp nhận event thật từ UA |
| Giám sát tổng | Lưới nhiều nguồn WebRTC từ MediaMTX | Nguồn demo phát lặp file; chưa có quản trị catalog camera cố định |
| Kho video | Ghi segment, metadata, timeline, xem/tải, bảo toàn, xóa | Chưa có ingest ảnh, cắt clip sự cố hoặc phân tích dữ liệu media |
| Log và audit | Seq/file, trace, audit nghiệp vụ, log bảo mật có giới hạn | Chưa phải hệ thống audit bất biến hoặc giao dịch chung với mọi thay đổi nghiệp vụ |

Nguồn yêu cầu đầu vào nằm ở thư mục UAV: [yêu cầu hệ thống trung tâm](<../../hệ thống phần mềm và màn hình hiển thị ở trung tâm.docx>), [kịch bản demo](../../Kich_ban_Demo_UAV_United_Aircraft-v2.docx), [kế hoạch kiểm thử demo](../../Ke_hoach_kiem_thu_demo_UAV_UA_Geleximco.docx). Các hạng mục trong tài liệu đầu vào không tự động được coi là đã có trong phần mềm.

## 2. Kiến trúc và dữ liệu

```mermaid
flowchart LR
    UI[React: GIS, điều hành, giám sát, quản trị] --> API[ASP.NET Core: API và phân quyền]
    API --> DB[(PostgreSQL / PostGIS)]
    API --> SIM[IUaGateway: SimulatedUaGateway]
    SIM --> HUB[SignalR telemetry và command event]
    HUB --> UI
    API --> TERRAIN[Cesium World Terrain]
    SYNC[Worker đồng bộ công trình] --> OSM[OSM Map API]
    SYNC --> TERRAIN
    SYNC --> DB
    UI --> MTX[MediaMTX: WebRTC]
    MTX --> DISK[File ghi hình trên storage]
    WORKER[MediaArchiveWorker] --> DISK
    WORKER --> DB
```

Backend là .NET 10; frontend là React/TypeScript/Vite, MapLibre và CesiumJS. `IUaGateway` là ranh giới thay adapter, hiện được đăng ký bằng `SimulatedUaGateway`. Các service mission, execution, command và cảnh báo đang dùng triển khai lưu PostgreSQL. Các lớp `InMemory*` không phải bằng chứng nghiệp vụ đang dùng RAM: phải đối chiếu đăng ký trong [Program.cs](../src/Ioc.Api/Program.cs); riêng `InMemoryMissionStartService` vẫn là bộ điều phối start trong tiến trình, gọi các service lưu DB.

| Dữ liệu | Nơi lưu và quy tắc |
|---|---|
| UAV, Dock | Catalog DB, mỗi UAV có một `HomeDockId`, Dock ghép cặp UAV |
| Telemetry | Trạng thái runtime trong simulator và snapshot mới nhất trong DB; chưa phải kho lịch sử telemetry đầy đủ |
| Tuyến mẫu | `mission_definitions` và waypoint; sửa cùng ID, tăng `Version` |
| Chuyến bay | `mission_executions`, snapshot waypoint độc lập, live plan và lịch sử revision |
| Lệnh | `vehicle_commands`, khóa idempotency theo UAV/loại lệnh/key, trạng thái và thông báo |
| Công trình | Tile đồng bộ, XML OSM gốc, footprint và cao độ mặt đất trong PostGIS |
| Cảnh báo | Vị trí, loại, mức độ, nguồn, trạng thái và thời gian xử lý |
| Media | File trên storage; `media_assets` giữ metadata, SHA-256, liên kết và retention |
| Danh tính và audit | ASP.NET Core Identity và `audit_events` |

Khởi động API áp dụng migration, tạo catalog demo/cảnh báo nếu chưa có và bootstrap Admin khi cần. Dock demo mới lấy cao độ terrain thật; lỗi terrain làm khởi tạo thất bại, không thay bằng cao độ giả. Không tự tạo tuyến mẫu cho mọi UAV.

Sau restart API, simulator không khôi phục task bay: execution chưa kết thúc thành `Failed/SIMULATOR_RESTARTED`, command dở dang thành `Unknown`; snapshot chuyển tiếp được đưa về `Holding` nếu còn trên không hoặc `Standby` nếu ở mặt đất. Cần thay cơ chế này bằng đối soát UA khi có thiết bị thật.

## 3. Quy ước tọa độ và cao độ

- Tọa độ địa lý WGS84: latitude/longitude theo độ; GeoJSON dùng thứ tự `[longitude, latitude]`.
- Dock, UAV, waypoint, terrain và đỉnh công trình đều dùng **cao độ tuyệt đối WGS84 ellipsoid**, đơn vị mét. `AltitudeReference` là `Wgs84Ellipsoid`; UI không cho người dùng chọn datum.
- Chiều cao công trình và clearance là khoảng cách. Cao độ đỉnh công trình bằng cao độ terrain tại công trình cộng chiều cao công trình; không cộng terrain lần nữa cho waypoint.
- Cao độ ellipsoid âm là hợp lệ và không đồng nghĩa nằm dưới mực nước biển. Dock trên mái cần cao độ khảo sát vị trí Dock, không dùng cao độ mặt đất để thay thế.
- Giới hạn simulator hiện tại: cao độ từ **−1000 đến 500 m**, tốc độ waypoint **1–30 m/s**, thời gian treo **0–600 s**. Đây là giới hạn phần mềm demo, chưa phải thông số được UA xác nhận.
- Thời gian API là `DateTimeOffset`; lưu/so sánh theo UTC. Giao diện hiển thị theo ngữ cảnh thời gian của trình duyệt.

Nguồn: [AltitudeDatum](../src/Ioc.Api/Domain/AltitudeDatum.cs), [domain mission](../src/Ioc.Api/Domain/Missions.cs).

## 4. Màn hình và điều hướng

| Route | Nghiệp vụ | Quyền mở màn |
|---|---|---|
| `/devices` | Inventory, telemetry; chọn UAV để mở GIS hoặc Live Monitor | `devices.read` |
| `/missions` | GIS 2D/3D, cảnh báo, tuyến mẫu, bắt đầu mission, chỉnh chuyến bay hiện tại | `map.read` |
| `/monitor` | Theo dõi một UAV, telemetry và can thiệp HOLD/RESUME/RTH/LAND | `camera.read` |
| `/executions` | Chuyến bay hiện tại/lịch sử, snapshot, live plan; xóa waypoint chưa hoàn thành | `executions.read` |
| `/surveillance` | Giám sát tổng độc lập, lưới nhiều nguồn camera/UAV | `camera.read` |
| `/media` | Truy xuất kho video theo nguồn, ngày và thời gian | `media.read` |
| `/profile` | Thông tin cá nhân và đổi mật khẩu | Đăng nhập |
| `/admin/accounts` | Tài khoản và gán nhóm | `accounts.manage` |
| `/admin/groups` | Nhóm và tập permission | `groups.manage` |
| `/admin/audit` | 100 audit mới nhất | `audit.read` |
| `/admin/media-storage` | Thống kê storage và đường dẫn vật lý | `system.manage` |

Menu điều hành hiện có 4 mục: Thiết bị, Live Monitor, GIS & Planner, Mission Executions. Giám sát tổng và kho media là trang riêng, không dùng thanh điều hướng điều hành. `/admin` dùng menu quản trị riêng. `/accounts` và `/groups` là đường dẫn chuyển tiếp cũ.

Quyền mở màn không thay thế quyền gọi API. GIS cần thêm quyền đọc thiết bị/tuyến/cảnh báo tương ứng để dùng đầy đủ dữ liệu. Một tài khoản chỉ có `map.read` chưa có trải nghiệm GIS đọc đầy đủ độc lập; một số lời gọi của Planner vẫn cần đối chiếu khi thiết kế nhóm tối giản.

Bắt đầu nhiệm vụ ở GIS, không ở Live Monitor. GIS ưu tiên chuyến bay đang chạy của UAV được chọn; tuyến mẫu vẫn là ngữ cảnh riêng. Bản nháp sửa chuyến bay được phân biệt với tuyến đang áp dụng. Công trình mặc định hiển thị, không có nút lọc công trình riêng.

Live Monitor hiện dùng ảnh nền mô phỏng khi không được truyền URL video; `MonitorPage` chưa nối luồng MediaMTX vào thành phần này. Giám sát tổng đã có WebRTC thật từ gateway. Không coi huy hiệu trạng thái UAV trên Live Monitor là bằng chứng camera đang phát trực tiếp. Điều khiển gimbal chưa có API và luồng hoàn chỉnh.

## 5. Danh tính, nhóm và quyền

### 5.1 Đăng nhập và quản trị tài khoản

AUTH-01: mật khẩu dùng ASP.NET Core Identity để băm và xác minh, không lưu mật khẩu gốc hoặc mã hóa thuận nghịch. Cookie `ioc.session` là HttpOnly, SameSite Strict, hết hạn 8 giờ và không tự kéo dài; Production yêu cầu Secure. API không dùng bearer access token cho phiên trình duyệt hiện tại.

AUTH-02: request thay đổi dữ liệu cần CSRF token từ `GET /api/auth/csrf`, gửi bằng `X-CSRF-TOKEN`. Login cũng cần CSRF. Login giới hạn 15 request/phút/IP; nhập sai 5 lần khóa tài khoản 15 phút. Đây không phải rate limit chung cho toàn bộ API.

AUTH-03: một tài khoản có nhiều nhóm, quyền hiệu lực là hợp các permission. Đổi quyền/nhóm, khóa tài khoản, đổi mật khẩu hoặc logout cập nhật security stamp và thu hồi phiên/realtime liên quan. Endpoint mới chưa có policy tường minh bị chặn mặc định.

AUTH-04: Admin chỉ được tạo qua bootstrap hệ thống khi chưa có Admin hoạt động. API quản trị không cho tạo tài khoản Admin, cấp/gỡ nhóm Admin hoặc sửa nhóm Admin, kể cả người gọi là Admin. Không được khóa Admin hoạt động cuối cùng. Nhóm có đủ permission nhưng không mang vai trò Admin không có đặc quyền quản trị nhóm Admin.

AUTH-05: người quản trị được ủy quyền chỉ gán permission/nhóm trong quyền mình đang có; đồng thời quyền hiện tại của tài khoản/nhóm đích phải nằm trong phạm vi quản lý. Chuẩn hóa tên nhóm, chống lách bằng hoa/thường hoặc khoảng trắng. Không có API xóa tài khoản/nhóm; tài khoản có thể bị vô hiệu hóa.

### 5.2 Nhóm mặc định

Đang có **5 nhóm mặc định, 27 permission**. Các nhóm có sẵn ngoài Admin không bị ghi đè tùy chỉnh mỗi lần khởi động.

| Nhóm | Quyền mặc định |
|---|---|
| `Admin` | Toàn bộ 27 permission |
| `Viewer` | Đọc thiết bị, camera, lệnh, mission, execution, cảnh báo, GIS và media |
| `IncidentOperator` | Viewer + tạo/sửa và xử lý cảnh báo + gắn liên kết media |
| `Planner` | Viewer + tạo/sửa/xóa/gắn tuyến và chạy preflight |
| `FlightOperator` | Viewer + preflight/start/amend + HOLD/RESUME/RTH/LAND + gắn liên kết media |

| Nhóm permission | Giá trị |
|---|---|
| Quan sát | `devices.read`, `camera.read`, `commands.read`, `map.read` |
| Tuyến mẫu | `missions.read`, `missions.write`, `missions.delete`, `missions.assign` |
| Bay và execution | `missions.preflight`, `missions.start`, `executions.read`, `executions.amend` |
| Lệnh | `commands.hold`, `commands.resume`, `commands.rth`, `commands.land`, `commands.manual` |
| Cảnh báo | `alerts.read`, `alerts.write`, `alerts.resolve` |
| Media | `media.read`, `media.write`, `media.manage` |
| Quản trị | `accounts.manage`, `groups.manage`, `audit.read`, `system.manage` |

`commands.manual` cho nhánh lệnh thủ công như TAKEOFF của simulator, không nằm trong nhóm FlightOperator mặc định. Không dùng nhánh này thay thế luồng start có preflight của mission. Nguồn quyền chuẩn: [Permissions.cs](../src/Ioc.Api/Security/Permissions.cs).

## 6. Tuyến mẫu và chuyến bay

### 6.1 Phân biệt các đối tượng

| Đối tượng | Ý nghĩa |
|---|---|
| `MissionDefinition` | Tuyến mẫu dành cho một UAV/Home Dock; loại `Patrol` hoặc `IncidentResponse` |
| `Version` | Số lần sửa của cùng definition ID; không phải ID bản V1/V2 riêng |
| `MissionExecution` | Một chuyến bay, giữ definition ID/version và snapshot waypoint tại lúc tạo |
| `WaypointSnapshot` | Nội dung tuyến gốc của chuyến bay; không bị sửa theo definition về sau |
| `LivePlan` | Tuyến đang thực thi, revision, điểm đã xong/điểm hiện tại, thời lượng quan sát và lịch sử điều chỉnh |
| `VehicleCommand` | Yêu cầu điều khiển với vòng đời riêng, có thể liên kết execution |

### 6.2 MIS-01 — tạo/sửa/xóa tuyến mẫu

Tuyến phải có tên tối đa 120 ký tự, UAV hợp lệ/online và Home Dock tồn tại; có 1–100 waypoint hợp lệ. Hai waypoint liền nhau trùng vị trí bị từ chối. Lưu draft kiểm tra cấu trúc và giới hạn nhưng chưa chứng nhận đủ khả năng bay: clearance/pin phải qua preflight trước start.

Chỉ sửa tuyến `Draft`. Lưu sửa giữ ID, tăng `Version`, thay danh sách waypoint. Nút Lưu chỉ bật khi nội dung khác bản đã lưu. Không có kho bản ghi definition V1/V2 độc lập để mở lại; lịch sử chuyến bay dựa vào snapshot execution.

Xóa tuyến là xóa mềm sang `Deleted`, ẩn khỏi danh sách lập kế hoạch. Tuyến `Active` bị chặn xóa; phải unset trước. Snapshot chuyến bay không phụ thuộc việc tuyến còn xuất hiện trong danh sách. Hiện chưa có API dọn/xóa execution hoặc cơ chế purge definition đã xóa mềm.

### 6.3 MIS-02 — gắn/gỡ tuyến

Mỗi UAV có tối đa một tuyến `Active`, hoặc không có tuyến nào. Set tuyến khác đưa tuyến trước về `Draft`; unset đưa tuyến về `Draft`. `Inactive` còn tồn tại trong enum/dữ liệu cũ và có thể đưa về draft; không phải một bước bắt buộc của luồng mới. Gắn/gỡ tuyến không sửa snapshot hoặc đường bay của execution đang chạy.

### 6.4 MIS-03 — bắt đầu mission

Điều kiện: có `missions.start` và `missions.preflight`, tuyến đã gắn đúng ID/version đang xem, UAV chưa có execution hoạt động và preflight đạt.

1. GIS đối chiếu bản đang thiết lập với tuyến đã gắn; thay đổi chưa lưu/chưa gắn không được coi là tuyến sẵn sàng bay.
2. `POST .../missions/start` gửi `idempotencyKey`; frontend kèm definition ID và version. API cho phép hai trường đối chiếu này vắng mặt, khi đó dùng tuyến đang gắn.
3. Backend khóa start theo UAV, chạy preflight mới và kiểm tra lại tuyến gắn sau khi preflight xong.
4. Chỉ khi đạt mới tạo execution/snapshot, gửi START_MISSION qua gateway và gắn command vào execution.
5. HTTP 202 là IOC đã nhận yêu cầu, không phải UAV đã cất cánh hoặc đã hoàn thành mission. UI tiếp tục theo dõi telemetry/command/execution.

Gửi lại cùng key hợp lệ trả chuyến bay/lệnh trước đó; không tạo chuyến bay thứ hai. Thay ID/version so với kết quả cũ bị từ chối. Người dùng hủy chờ HTTP không đồng nghĩa hủy start đã được backend nhận: phải đối soát execution trước khi thử thao tác khác.

### 6.5 Trạng thái

```mermaid
stateDiagram-v2
    Created --> Uploading
    Uploading --> Ready
    Ready --> Starting
    Starting --> Executing
    Executing --> Paused: HOLD hoặc kiểm tra sửa tuyến
    Paused --> Executing: RESUME hoặc áp dụng hợp lệ khi trước đó không HOLD
    Executing --> Returning: hoàn tất waypoint
    Returning --> Landing
    Landing --> Completed
    Executing --> Aborting: LAND hoặc RTH thủ công đã được duyệt
    Paused --> Aborting: LAND hoặc RTH thủ công đã được duyệt
    Aborting --> Aborted
```

Sơ đồ là luồng chính, không biểu diễn mọi cạnh lỗi/tạm dừng khi RTH. Enum execution còn có `Cancelled`, `Failed`; các trạng thái kết thúc là `Completed`, `Cancelled`, `Failed`, `Aborted`. HOLD không làm mission Completed. RTH thủ công hoàn tất command quay về, còn execution bị can thiệp kết thúc `Aborted`; khác với đường về tự động cuối mission dẫn tới `Completed`.

Command có các trạng thái `Created`, `Accepted`, `Executing`, `Completed`, `Cancelled`, `Rejected`, `Failed`, `Unknown`. Trạng thái command, execution và trạng thái vật lý UAV là ba thông tin riêng, không suy diễn lẫn nhau.

## 7. Kiểm tra khả năng bay và dữ liệu địa hình

### 7.1 FLT-01 — preflight trước start

Kiểm tra đăng ký/online, trạng thái UAV, telemetry còn mới, sức khỏe controller/motor, liên kết điều khiển/dữ liệu, failsafe, nguồn điện/mạng/Dock controller, pad và thời tiết. Với mission mới, UAV phải dưới đất, đúng Home Dock, Dock xác nhận đúng UAV ở vị trí `Aligned`, khoảng cách GPS tới Dock không quá 5 m.

Pin dự kiến được tính từ pin và thời gian bay còn lại trên telemetry. Thời gian gồm allowance cất/hạ cánh, lên khỏi Dock, từng chặng ngang/đứng, thời gian treo và quay về/hạ cánh; vận tốc leo/hạ dùng chung cấu hình với simulator. Thiếu endurance hoặc pin dự kiến khi đáp dưới ngưỡng dự phòng thì từ chối.

Kiểm tra terrain/công trình dọc tuyến và kết quả preflight phía UA. Hiện kết quả UA là mô phỏng. Một check `Failed` làm assessment `Rejected`; cảnh báo dữ liệu OSM hạn chế không phải xác nhận không có vật cản. Assessment có ID, thời hạn, kết quả từng check và số đo; start không dùng lại một assessment cũ trên UI để bỏ qua kiểm tra.

| Cấu hình mặc định | Giá trị |
|---|---|
| Pin dự phòng khi đáp | 20% |
| Telemetry tối đa | 10 s |
| Hiệu lực assessment hiển thị | 30 s |
| Allowance cất/hạ cánh | 30 s, cộng thời gian chuyển động đứng |
| Cao độ cất cánh danh định | 80 m ellipsoid; nâng nếu cần clearance tại Dock |
| Vận tốc leo / hạ | 8 / 5 m/s |
| Khoảng lấy mẫu terrain / giới hạn mẫu | 50 m / 2000 |
| Clearance terrain | 30 m |
| Khoảng lấy mẫu công trình / buffer ngang | 5 m / 5 m |
| Clearance trên công trình | 15 m |
| Cao độ RTH tối thiểu danh định / trần planner | 60 / 500 m ellipsoid |
| Vận tốc RTH / độ lệch tìm đường vòng tối đa | 12,5 m/s / 300 m |

Đây là mặc định, không phải mọi giá trị đang có hiệu lực: cấu hình môi trường/User Secrets có thể ghi đè. Xem [PreflightOptions](../src/Ioc.Api/Services/PreflightOptions.cs) và [appsettings](../src/Ioc.Api/appsettings.json).

### 7.2 GEO-01 — đồng bộ công trình

Nguồn tải hiện tại là **OSM Map API**, không còn chuỗi ưu tiên Overpass rồi fallback OSM ở thời điểm gửi mission. Worker kiểm tra tile đến hạn mỗi 5 phút; mỗi tile bình thường được thử đồng bộ tối đa một lần/24 giờ theo `AttemptedAt`, kể cả lần thử lỗi. Một lượt có nhiều tile và có thể gọi bổ sung relation: không phải toàn tuyến chỉ có một request/ngày.

Cấu hình hiện tại dùng hành lang từ `Data/phap-van-cau-gie.geojson`, buffer 1000 m, thêm vùng demo. Bounding box bao ngoài là South 20.69, North 21.0, West 105.83, East 105.935; vùng bổ sung demo là 20.980–21.000 / 105.845–105.870. Có file hành lang thì không đồng nghĩa tải toàn bộ hình chữ nhật bao ngoài.

Đồng bộ lưu footprint, chiều cao và cao độ mặt đất lấy từ terrain; giữ XML để đọc thêm bề mặt cho tìm điểm đáp. Thay tile trong transaction; lỗi không xóa snapshot thành công gần nhất. Có khóa PostgreSQL chống các lượt đồng bộ chạy chồng.

Preflight, amend, RTH và LAND đọc công trình/bề mặt từ PostGIS; không gọi OSM/Overpass để bổ sung dữ liệu ngay lúc bay. Tất cả tile cần cho điểm lấy mẫu và buffer phải có dữ liệu đủ mới, mặc định tối đa 48 giờ. Thiếu/quá hạn thì từ chối, không hiểu là hành lang trống. GIS có thể trả dữ liệu kèm cờ `complete`, `stale`, `failedTiles` để hiển thị trạng thái.

Terrain vẫn được lấy từ Cesium World Terrain và có cache tile terrain; việc lưu công trình vào DB không loại bỏ phụ thuộc mạng của terrain hoặc bản đồ nền. OSM/DEM không đảm bảo cập nhật người, xe, dây điện, cây, cần cẩu hoặc vật cản tạm thời.

## 8. Can thiệp chuyến bay

### 8.1 FLT-02 — HOLD/RESUME

HOLD dừng tác vụ bay tại vị trí hiện tại, execution sang `Paused`, giữ waypoint/tiến độ và thời gian quan sát đã làm. RESUME tiếp tục công việc còn lại; không bắt đầu lại mission hoặc đánh dấu hoàn thành do đang giữ vị trí. Thời gian HOLD không cộng vào thời gian treo tại waypoint.

HOLD/RESUME cũng hỗ trợ tác vụ RTH có context. RESUME sau HOLD trong RTH phải kiểm tra/lập lại đường về còn lại trước khi di chuyển.

### 8.2 FLT-03 — điều chỉnh tuyến đang bay

Cho phép khi execution đang `Executing` hoặc `Paused` và chưa vào pha về/hạ cánh. Có `executions.read` và `executions.amend`. Từ Live Monitor mở sửa tuyến trên GIS 2D; Mission Executions cũng có xóa waypoint qua cùng API.

Request là toàn bộ danh sách waypoint mới, `expectedRevision` và `idempotencyKey`. Mỗi waypoint có UUID khác rỗng/không trùng; điểm giữ lại giữ ID, điểm thêm có ID mới. Backend đánh lại `Sequence`. Toàn bộ prefix waypoint đã hoàn thành phải giữ nguyên nội dung/thứ tự/ID. Không được sửa lịch sử bằng cách xóa hoặc di chuyển điểm đã xong.

Trong khi kiểm tra, UAV giữ vị trí. Kiểm tra tuyến nối **từ tọa độ UAV thực tế**, điểm còn lại, thời gian treo, terrain/công trình và pin gồm đường về. Thời hạn kiểm tra 30 s. Thành công mới lưu live plan/revision và áp dụng; snapshot gốc và definition không đổi. Trước đó đã HOLD thì không tự resume. Trước đó đang chạy có thể tiếp tục sau khi áp dụng hợp lệ.

| Can thiệp | Hành vi |
|---|---|
| Thêm/bớt/đổi thứ tự điểm chưa xong | Kiểm tra toàn bộ phần còn lại trước khi áp dụng |
| Đổi điểm quan sát | Hiện được hiểu là đổi tọa độ/cao độ waypoint, không phải xoay gimbal tới mục tiêu |
| Đổi thời gian treo | Là tổng thời lượng quan sát: đã làm 20 s, đổi thành 90 s thì còn 70 s |
| Đổi vị trí điểm đang quan sát | Bắt đầu lại thời gian quan sát tại điểm mới |
| Xóa hết điểm còn lại | `Paused/AwaitingInstructions`, không tự Completed hoặc RTH |
| Revision cũ hoặc chỉnh điểm đã xong | Từ chối; cần tải lại tuyến hiện hành |
| Không đủ pin/clearance, thiếu dữ liệu hoặc timeout | Giữ plan cũ, mission vẫn tạm dừng |
| RTH/LAND đến khi đang kiểm tra sửa | Lệnh điều khiển mới có ưu tiên; kết quả amend đến muộn không được ghi đè |

Ranh giới xác nhận hiện tại là lưu plan và thay runtime của simulator. Với UA thật phải chờ ACK/đối soát thiết bị, chưa thể coi lưu DB là UAV đã áp dụng.

### 8.3 FLT-04 — RTH

RTH giữ vị trí khi tìm tuyến về Home Dock từ vị trí hiện tại. Thử tuyến thẳng/nâng cao độ, rồi các hành lang lệch hai phía trong giới hạn. Kiểm tra terrain, công trình, cột leo và cột hạ cánh; dùng nguồn dữ liệu như preflight.

Chỉ abort execution hiện tại khi đã có đường về đạt kiểm tra. Thiếu dữ liệu, timeout 30 s hoặc không có đường hợp lệ: command `Failed`, UAV giữ vị trí và mission được giữ tạm dừng để xử lý tiếp. Không bay về thẳng bằng tuyến chưa kiểm tra. RTH tự động cuối mission cũng dùng planner này.

LAND vẫn khả dụng khi RTH đang tính đường, đang bay hoặc đang HOLD. Một UAV giữ khóa không chặn các UAV khác. LAND được phép hủy tác vụ RTH và TAKEOFF thủ công đang giữ khóa; kết quả cũ đến muộn không được giành lại điều khiển.

### 8.4 FLT-05 — LAND khẩn cấp

LAND tiếp quản và abort mission đang chạy, giữ vị trí để tìm điểm đáp trước khi hạ. Planner xem Home Dock khả dụng và các vùng OSM có nhãn đất phù hợp; loại vùng nước, đường/đường sắt, công trình, cây và bề mặt chưa xác định. Trong tập ứng viên được lấy mẫu, chọn điểm gần nhất đạt kiểm tra, không tuyên bố tìm được nghiệm tối ưu toàn cục.

Mặc định tìm trong bán kính 300 m, bãi đáp bán kính 5 m, độ dốc tối đa 5°, thời hạn tìm 20 s. Kiểm tra đường tiếp cận, cột hạ và endurance còn lại; không áp ngưỡng dự phòng 20% của mission thường vào tình huống đáp khẩn cấp.

Điểm được chọn xuất qua telemetry `landingTarget`, marker L và đường tiếp cận trên GIS; Live Monitor có liên kết xem điểm đáp. Không có điểm đạt hoặc thiếu dữ liệu: command `Failed`, không bắt đầu hạ theo điểm chưa xác minh; UAV giữ vị trí. Execution đã bị LAND tiếp quản không tự được khôi phục khi tìm điểm đáp thất bại.

Kết quả này là sàng lọc simulator theo dữ liệu bản đồ, không xác nhận bãi đang trống ở thời điểm hạ. Failsafe mất link, pin cạn và tránh va chạm thật phải thống nhất với UA.

## 9. Cảnh báo giao thông

ALT-01: tạo/cập nhật cảnh báo gồm tiêu đề, mô tả, loại, mức độ, tọa độ, thông tin đoạn đường/làn/km, nguồn và thời điểm phát hiện. Tạo mới bắt đầu `New`.

Loại gồm Accident, Congestion, StoppedVehicle, WrongWayVehicle, Obstacle, LostCargo, FireOrSmoke, Pedestrian, RoadDamage, WeatherHazard, Other/Unknown. Mức độ Low/Medium/High/Critical. Trạng thái New, Acknowledged, Investigating, Resolved, Dismissed; API kiểm tra giá trị và cập nhật thời gian xử lý, chưa triển khai workflow phê duyệt nhiều cấp.

GIS cho ghi nhận thủ công bằng chọn vị trí rồi nhập thông tin. Có thể khởi tạo tuyến `IncidentResponse` từ vị trí cảnh báo, nhưng mission và cảnh báo chưa có liên kết nghiệp vụ trực tiếp được lưu. Chưa có hệ thống tự phát hiện AI hoặc tự cắt media bằng event sự cố.

## 10. Video trực tiếp và kho lưu trữ

### 10.1 VID-01 — giám sát tổng

`/surveillance` mặc định lưới 2×2, có 3×3/4×4, tối đa 16 nguồn chọn cùng lúc. Lựa chọn lưới/nguồn lưu localStorage theo tài khoản. Trang độc lập, không tải inventory/telemetry và không mang nghiệp vụ điều khiển UAV.

Backend lấy danh sách path từ MediaMTX Control API, chấp nhận namespace `uav/{vehicleId}` và `camera/{sourceId}` với ID chữ/số/gạch ngang/gạch dưới, dài 1–100. Trả `id`, `sourceType`, `whepEndpoint`, `ready`. Lỗi gateway trả 503. Sẵn sàng ở gateway không đồng nghĩa trình duyệt đã phát được; ô video theo dõi kết nối/phát và cho thử lại.

Cấu hình hiện tại chờ nguồn **publish RTSP** vào cổng 8554; frontend đọc WebRTC/WHEP qua 8889 và ICE UDP 8189. Đây không phải HTTP GET/POST để đẩy/nhận RTSP. Pull camera cần cấu hình source riêng khi có địa chỉ và thông tin tích hợp.

Profile Docker `demo` tạo 4 luồng `camera/DEMO-LIVE-01..04` từ file trong `infrastructure/media/demo/originals`. Chúng phát lặp, không đại diện camera đang hoạt động ngoài hiện trường và được đặt `record: false` để không lưu lặp vô hạn.

### 10.2 MED-01 — ghi hình và lập chỉ mục

Nguồn thật trong namespace được phép mặc định ghi fMP4: part 1 s, segment mục tiêu 5 phút. MediaMTX ghi file dưới `infrastructure/media/recordings`; hook khi đóng segment tạo marker `.complete` kèm duration theo cách rename nguyên tử. `MediaArchiveWorker` quét mỗi phút, kiểm tra file/marker, tính SHA-256 và thêm metadata. Segment đang ghi chưa xuất hiện như bản ghi hoàn tất.

Metadata có nguồn UAV/camera, khoảng bắt đầu/kết thúc, dung lượng, checksum, retention, cờ bảo toàn, trạng thái và liên kết execution/cảnh báo. Tự liên kết UAV vào execution chỉ khi toàn bộ segment nằm trong khoảng chuyến bay. API hiện cho gắn/gỡ execution; liên kết cảnh báo mới là trường dữ liệu, chưa có luồng cập nhật hoàn chỉnh.

Không có API hay UI upload file tùy ý. Model có `MediaKind.Image` nhưng worker hiện chỉ ingest video MP4 hoàn tất; chưa có luồng ingest ảnh sự cố. Video giám sát liên tục không tự mang nhãn sự cố.

### 10.3 MED-02 — truy xuất và bảo toàn

Kho lọc theo nguồn, ngày/giờ, execution hoặc alert; có timeline cả ngày và xem tiếp các segment cùng nguồn. List phân trang tối đa 100 mục/lần; timeline tối đa một ngày và 2000 segment, vượt giới hạn thì phải thu hẹp khoảng thời gian.

Xem/tua/tải dùng API IOC có cookie và hỗ trợ HTTP Range. Không chuyển mã; codec phải được trình duyệt hỗ trợ. File vật lý không nằm trong PostgreSQL và không mất chỉ vì tạo lại container có cùng bind mount.

Retention mặc định 7 ngày từ lúc kết thúc segment; 0 là không tự hết hạn. IOC sở hữu việc xóa, MediaMTX đặt `recordDeleteAfter: 0s`. Bản `IsProtected` không bị tự xóa và cũng chặn xóa thủ công; phải bỏ bảo toàn trước. Không có chính sách tự xóa theo dung lượng đĩa. Worker xử lý từng đợt tối đa 100 mục hết hạn, nên thời điểm dọn có thể trễ so với `RetentionUntil`.

Các trạng thái media: Ready, Deleting, Deleted, Missing. Bản ghi đã xóa giữ dấu trong DB để không được import lại chỉ vì file xuất hiện lại. Quan hệ media–execution dùng SetNull khi execution bị xóa ở DB; hiện không có API xóa execution.

MediaMTX demo hiện cho phép truy cập nội bộ không cần IOC cookie và chỉ bind cổng host vào loopback. Quyền `camera.read` bảo vệ API khám phá nguồn, chưa bảo vệ trực tiếp WHEP/RTSP. Phải bổ sung xác thực gateway/TLS/chính sách mạng trước khi mở sang mạng IOC; không coi phân quyền metadata là đã bảo vệ toàn bộ luồng video.

## 11. API IOC hiện có

Các đường dẫn dưới đây là hợp đồng nội bộ hiện tại. JSON dùng camelCase và enum dạng chuỗi. Các quyền nối bằng `+` đều bắt buộc; quyền trong ngoặc không phải chọn một. API chưa có tài liệu OpenAPI/Swagger sinh tự động.

### 11.1 Danh tính và quản trị

| Method | Path | Quyền/điều kiện |
|---|---|---|
| GET | `/api/health` | Anonymous |
| GET | `/api/auth/csrf` | Anonymous; cấp token CSRF |
| POST | `/api/auth/login` | Anonymous + CSRF + login rate limit |
| GET | `/api/auth/me` | Đăng nhập |
| POST | `/api/auth/logout` | Đăng nhập + CSRF |
| POST | `/api/auth/password` | Đăng nhập + CSRF |
| GET | `/api/admin/accounts` | `accounts.manage` |
| POST | `/api/admin/accounts` | `accounts.manage` + kiểm tra phạm vi cấp quyền |
| PUT | `/api/admin/accounts/{id}` | `accounts.manage` + phạm vi đích/nhóm mới |
| GET | `/api/admin/groups` | `accounts.manage`; nhóm có thể gán trong phạm vi |
| GET | `/api/admin/permissions` | `groups.manage`; permission có thể cấp |
| GET | `/api/admin/group-permissions` | `groups.manage` |
| POST | `/api/admin/group-permissions` | `groups.manage` + phạm vi permission |
| PUT | `/api/admin/group-permissions/{name}` | `groups.manage` + phạm vi hiện tại và mới |
| GET | `/api/admin/audit` | `audit.read`; 100 bản mới nhất |
| GET | `/api/admin/media-storage` | `system.manage` |
| POST | `/api/dev/simulator/reset` | Chỉ Development + `system.manage` + CSRF |

Login nhận `userName`, `password`; đổi mật khẩu nhận `currentPassword`, `newPassword`. Tạo tài khoản nhận `userName`, `displayName`, `password`, `groups`; cập nhật nhận `displayName`, `enabled`, `groups`. Nhóm quyền nhận `name`, `permissions`. Không trả password hash trong AccountView.

### 11.2 Thiết bị, mission và cảnh báo

| Method | Path | Quyền |
|---|---|---|
| GET | `/api/vehicles` | `devices.read` |
| GET | `/api/vehicles/{vehicleId}` | `devices.read` |
| GET | `/api/vehicles/{vehicleId}/telemetry` | `devices.read` |
| GET | `/api/vehicles/{vehicleId}/video-session` | `devices.read` + `camera.read` |
| GET | `/api/vehicles/{vehicleId}/commands/available` | `devices.read`; lọc theo quyền từng command |
| POST | `/api/vehicles/{vehicleId}/commands` | `devices.read` + quyền command tương ứng |
| GET | `/api/docks` | `devices.read` |
| GET | `/api/docks/{dockId}` | `devices.read` |
| GET | `/api/docks/{dockId}/telemetry` | `devices.read` |
| GET | `/api/commands` | `commands.read`; query `vehicleId` tùy chọn |
| GET | `/api/missions` | `missions.read`; query `vehicleId` tùy chọn |
| GET | `/api/missions/{missionId}` | `missions.read` |
| POST | `/api/missions/validate` | `missions.read` |
| POST | `/api/missions` | `missions.read` + `missions.write` |
| PUT | `/api/missions/{missionId}` | `missions.read` + `missions.write` |
| DELETE | `/api/missions/{missionId}` | `missions.read` + `missions.delete` |
| POST | `/api/missions/{missionId}/set-active` | `missions.read` + `missions.assign` |
| POST | `/api/missions/{missionId}/unset-active` | `missions.read` + `missions.assign` |
| GET | `/api/vehicles/{vehicleId}/active-mission` | `missions.read` |
| POST | `/api/vehicles/{vehicleId}/missions/preflight` | `missions.preflight` |
| POST | `/api/vehicles/{vehicleId}/missions/start` | `missions.start` + `missions.preflight` |
| GET | `/api/mission-executions` | `executions.read`; query `vehicleId` tùy chọn |
| GET | `/api/mission-executions/{executionId}` | `executions.read` |
| GET | `/api/vehicles/{vehicleId}/active-mission-execution` | `executions.read` |
| PUT | `/api/mission-executions/{executionId}/route` | `executions.read` + `executions.amend` |
| GET | `/api/traffic-alerts` | `alerts.read`; query `status`, `type`, `severity` |
| GET | `/api/traffic-alerts/{alertId}` | `alerts.read` |
| POST | `/api/traffic-alerts` | `alerts.read` + `alerts.write` |
| PUT | `/api/traffic-alerts/{alertId}` | `alerts.read` + `alerts.write` |
| PATCH | `/api/traffic-alerts/{alertId}/status` | `alerts.read` + `alerts.resolve` |
| GET | `/api/gis/buildings` | `map.read`; truyền cả 4 bounds hoặc không truyền |

Lệnh nhận `{ "type": "HOLD", "idempotencyKey": "<key-cua-thao-tac>" }`. Các loại lệnh người vận hành đang dùng: HOLD, RESUME, RTH, LAND; TAKEOFF còn ở API simulator. `commands/available` là nguồn xác định nút khả dụng theo trạng thái và quyền, backend vẫn kiểm tra lại lúc gửi.

Lưu/validate definition nhận `name`, `vehicleId`, `type`, `waypoints`. Mỗi waypoint nhập `latitude`, `longitude`, `altitudeMeters`, `altitudeReference`, `speedMetersPerSecond`, `holdSeconds`; sequence và ID tuyến mẫu do backend tạo.

Start nhận `idempotencyKey`, `missionDefinitionId`, `missionDefinitionVersion`. Amend nhận `expectedRevision`, `idempotencyKey`, `waypoints` dạng đầy đủ có `id`, `sequence` và các trường vị trí/độ cao/tốc độ/thời gian treo. Model chi tiết: [Missions.cs](../src/Ioc.Api/Domain/Missions.cs), [Preflight.cs](../src/Ioc.Api/Domain/Preflight.cs), [TrafficAlerts.cs](../src/Ioc.Api/Domain/TrafficAlerts.cs).

### 11.3 Video và media

| Method | Path | Quyền |
|---|---|---|
| GET | `/api/surveillance/sources` | `camera.read` |
| GET | `/api/media` | `media.read`; query nguồn, execution, alert, khoảng giờ, offset |
| GET | `/api/media/sources` | `media.read` |
| GET | `/api/media/timeline` | `media.read`; `sourceType`, `sourceId`, `from`, `to` |
| GET | `/api/media/{id}` | `media.read` |
| GET | `/api/media/{id}/content` | `media.read`; `download=true` để tải file |
| PUT | `/api/media/{id}/links` | `media.read` + `media.write`; body `missionExecutionId` hoặc null |
| PUT | `/api/media/{id}/protection` | `media.read` + `media.manage`; body `isProtected` |
| DELETE | `/api/media/{id}` | `media.read` + `media.manage` |

### 11.4 Kết quả, lỗi và realtime

HTTP 200/201/204 dùng cho đọc/tạo/cập nhật đã xử lý; 202 cho command/start được tiếp nhận. Không có mission đang gắn hoặc execution đang hoạt động trả 204 ở endpoint tương ứng.

400: dữ liệu không hợp lệ; 401: chưa đăng nhập/phiên hết hiệu lực; 403: thiếu quyền/phạm vi; 404: không có tài nguyên; 409: xung đột trạng thái/revision, preflight từ chối hoặc ràng buộc DB; 429: login quá tần suất; 503: không lấy được nguồn giám sát. Lỗi bất ngờ trả 500. Thông tin lỗi có `traceId`, header `X-Trace-Id`; lỗi preflight có `assessment`, lỗi validation có `errors` khi do exception handler chuẩn xử lý. Một số endpoint trả ProblemDetails/JSON trực tiếp, không phải mọi body lỗi đều cùng một schema.

SignalR `/hubs/telemetry` yêu cầu `devices.read`, đóng kết nối khi phiên hết hạn. Event `telemetryUpdated` và `dockTelemetryUpdated` gửi vào nhóm `devices.read`; `commandStatusChanged` chỉ gửi vào nhóm `commands.read`. Cảnh báo hiện chưa có event realtime tương đương. Client tải snapshot qua HTTP và theo dõi hub; không dùng HTTP 202 để tự đặt trạng thái vật lý UAV thành hoàn thành.

## 12. Log, audit và dữ liệu nhạy cảm

AUD-01: middleware audit bao ngoài exception handler để nhìn được mã HTTP cuối cùng, nhưng **chỉ mở DbContext và ghi sau khi pipeline xử lý xong**. Chỉ xét API có route thực và tài khoản đã xác thực.

| Sự kiện | Cách ghi hiện tại |
|---|---|
| Đăng nhập thành công | Một audit với actor và HTTP status |
| Thay đổi tài khoản/quyền/mật khẩu, logout; lệnh UAV; thay đổi tuyến/execution/cảnh báo/media | Audit theo request hợp lệ; giữ kết quả nghiệp vụ lỗi 400/404/409 của thao tác quan trọng |
| Tải media `download=true` | Audit; kể cả tải dùng HTTP Range |
| Polling, validate/preflight, danh sách/timeline, phát video và Range xem lại | Không tạo audit DB |
| Chưa xác thực, 401/403, sai CSRF, rate limit hoặc không có route API phù hợp | Không tạo audit DB |
| Request 4xx | Bộ đếm bảo mật gộp 401/403/429/khác, ngân sách chung một dòng/phút/tiến trình; log HTTP chi tiết ở Debug |

Bản audit giữ actor, method, path, thời điểm, status, trace và ResourceLocation; không lưu body, mật khẩu, token hoặc toàn bộ query. API tra audit hiện trả 100 mục mới nhất, chưa có tìm kiếm/phân trang đầy đủ.

Code hiện xuất tổng hợp bảo mật khi có request mới và ngân sách cho phép, chưa tự flush theo timer. Phương án gộp mỗi 10 s đã được trao đổi nhưng **chưa áp dụng**. Giới hạn này chỉ dành cho bản tổng hợp bảo mật, không giới hạn audit từng thao tác quan trọng hoặc che lỗi server 5xx.

Audit được ghi sau nghiệp vụ, không cùng transaction với mọi thay đổi: nếu process dừng giữa hai bước có thể thiếu bản audit. Ghi audit lỗi tạo log Critical, không đảo ngược thao tác đã hoàn thành. Chưa có cơ chế chống sửa/xóa audit ở tầng DB hoặc lưu bất biến.

Log vận hành gửi Seq và file CLEF, có TraceId/VehicleId/ExecutionId/CommandId khi phù hợp. File giới hạn 7×10 MB, buffer Seq tối đa 50 MB; script Seq local thiết lập retention mặc định 7 ngày. Thư mục log và media không commit. Khóa backend để User Secrets/environment; biến Vite ở frontend có thể được người dùng trình duyệt đọc, không chứa bí mật cấp máy chủ.

## 13. Tiêu chí kiểm chứng và giới hạn nghiệm thu

| Mã | Tình huống phải đạt | Bằng chứng code/test chính |
|---|---|---|
| AUTH-01..05 | Sai quyền/CSRF bị chặn; không tự cấp Admin hoặc quyền vượt phạm vi; thu hồi phiên cũ | [AuthenticationTests](../tests/Ioc.Api.Tests/AuthenticationTests.cs) |
| MIS-01..02 | Chỉ sửa Draft, chặn xóa Active, unset không ảnh hưởng snapshot chuyến bay | [MissionTemplateEditingTests](../tests/Ioc.Api.Tests/MissionTemplateEditingTests.cs) |
| MIS-03 | Start theo tuyến/version, idempotent, không tạo execution khi preflight từ chối | [MissionExecutionStateTests](../tests/Ioc.Api.Tests/MissionExecutionStateTests.cs) |
| FLT-01 | Tính thời gian đổi cao độ; từ chối pin thiếu, UAV ngoài Dock, thiếu xác nhận pad, terrain/công trình chặn | [MissionPreflightServiceTests](../tests/Ioc.Api.Tests/MissionPreflightServiceTests.cs) |
| FLT-02..03 | HOLD giữ mission, RESUME tiếp tục; chỉnh tuyến có revision; giữ nguyên điểm đã hoàn thành | [ExecutionControlTests](../tests/Ioc.Api.Tests/ExecutionControlTests.cs), [ExecutionRoutePreflightTests](../tests/Ioc.Api.Tests/ExecutionRoutePreflightTests.cs) |
| FLT-04 | Không bay RTH chưa kiểm tra; LAND ngắt RTH và TAKEOFF; kết quả đến muộn không tiếp quản | [ReturnHomeCommandTests](../tests/Ioc.Api.Tests/ReturnHomeCommandTests.cs), [ReturnHomeRoutePlannerTests](../tests/Ioc.Api.Tests/ReturnHomeRoutePlannerTests.cs) |
| FLT-05 | Loại vùng đáp không phù hợp, kiểm tra độ dốc/tiếp cận/endurance; thiếu dữ liệu thì giữ vị trí | [EmergencyLandingPlannerTests](../tests/Ioc.Api.Tests/EmergencyLandingPlannerTests.cs) |
| GEO-01 | Lưu tile và cao độ thật; lỗi giữ snapshot cũ; thiếu/quá hạn thì chặn bay | [DatabaseBuildingDataTests](../tests/Ioc.Api.Tests/DatabaseBuildingDataTests.cs), [DockTerrainSynchronizerTests](../tests/Ioc.Api.Tests/DockTerrainSynchronizerTests.cs) |
| VID-01 | Giám sát độc lập với inventory; nguồn đúng namespace; yêu cầu quyền camera | [SurveillanceTests](../tests/Ioc.Api.Tests/SurveillanceTests.cs) |
| MED-01..02 | Không upload; import đúng một lần, Range/download, liên kết, bảo toàn và retention | [MediaArchiveTests](../tests/Ioc.Api.Tests/MediaArchiveTests.cs) |
| AUD-01 | Spam request bị chặn không tạo audit; burst dùng một ngân sách log chung; mã HTTP cuối đúng | [AuthenticationTests](../tests/Ioc.Api.Tests/AuthenticationTests.cs), [SecurityRejectionLogTests](../tests/Ioc.Api.Tests/SecurityRejectionLogTests.cs) |

Lượt kiểm chứng code gần nhất ngày 27/11/2026: 110/110 test backend trên DB PostGIS trống dùng riêng. Đợt sửa trước đó build frontend và kiểm tra trình duyệt cho Live Monitor. Lần cập nhật tài liệu này không phải một lần nghiệm thu mới, không chứng nhận các thao tác bay/video trên thiết bị UA thật. Một số hành vi UI và cảnh báo chưa có test tự động tương đương.

## 14. Những phần cần phát triển hoặc xác nhận tiếp

| Hạng mục | Việc còn thiếu |
|---|---|
| Adapter UA | Chốt SDK/API/MAVLink, transport, endpoint/port, chứng thực, giới hạn tần suất, ACK/event và môi trường test; chưa mặc định chọn UDP hay REST |
| Hợp đồng lệnh | Correlation/idempotency phía UA, hủy lệnh, thứ tự ưu tiên, timeout/retry và đối soát mất kết nối/restart |
| Trạng thái bay thật | Bỏ quy tắc restart của simulator; xác minh telemetry, authority, pin/endurance, datum, thời gian và failsafe |
| Chuyển quyền IOC–MQ20 | Luồng yêu cầu/cấp/thu hồi và khóa điều khiển từ ACK thật; trường ControlAuthority hiện chưa phải chức năng chuyển quyền |
| Camera/gimbal UAV | Đưa nguồn thật vào Live Monitor; pan/tilt/zoom, điểm nhìn và xác nhận trạng thái camera |
| Scheduling | Lịch tuần tra, timezone, bật/tắt lịch, điều kiện chạy, xung đột UAV, chống chạy trùng, nhật ký lần chạy; chưa có model/worker/API |
| Tạo waypoint tự động | Đường đầu vào, hành lang, mật độ waypoint, cao độ/tốc độ và preflight; chưa có thuật toán triển khai |
| AI và media sự cố | Ingest ảnh/clip, trích xuất từ video liên tục, event sự cố và nhãn/liên kết, pipeline phân tích |
| Camera cố định | Catalog/nguồn thật và quyền truy cập stream; không chỉ dùng path demo từ gateway |
| Hậu kiểm và dọn dữ liệu | Xóa execution thủ công, purge dữ liệu xóa mềm, lịch sử telemetry, báo cáo; chưa có đầy đủ API/UI |
| Vận hành thật | Gateway auth/TLS, mạng/ICE/TURN, backup/restore, đồng bộ thời gian, storage và audit bền vững |
| Chất lượng tài liệu/API | Sinh OpenAPI từ endpoint/DTO, rà nhóm quyền tối giản, bổ sung test UI và test đối tác theo ICD |

Không ghi các hạng mục này thành tính năng đã có chỉ vì schema hoặc giao diện hiện chứa một trường tương ứng. Khi nhận ICD UA, cập nhật hợp đồng tích hợp và các giới hạn simulator tại đây trước khi dùng làm căn cứ nghiệm thu.
