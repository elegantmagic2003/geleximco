# IOC Device Operations MVP

Phần mềm thử nghiệm để quản lý đội UAV và Dock tại IOC. Dự án đang dùng simulator nội bộ; chưa tích hợp API, SDK, telemetry hay video stream thật của United Aircraft.

> Đây là khung tham khảo trong khi chưa có specification/ICD chính thức từ UA. Các model, trạng thái và quy tắc lệnh hiện tại không được xem là hợp đồng tích hợp thật.

## Tra cứu log local với Seq

```powershell
docker compose up -d seq
powershell -NoProfile -ExecutionPolicy Bypass -File infrastructure/logging/Initialize-Seq.ps1
```

Mở **http://localhost:5341**, rồi chạy API như bình thường. Seq chỉ mở trên loopback,
dùng volume `ioc-seq-data`, cấu hình local không yêu cầu đăng nhập. Không dùng cấu hình
này để mở Seq ra LAN/Internet. Seq Individual dành cho một người dùng local;
[điều kiện sử dụng](https://datalust.co/pricing) khác khi dùng chung cho đội vận hành.

Script khởi tạo có thể chạy lại, tạo retention 7 ngày và ba signal: **IOC - Commands**,
**IOC - Warnings and Errors**, **IOC - Slow requests**. Có thể đổi `-RetentionDays` khi
khởi tạo instance mới; thay đổi policy đã có tại Settings → Retention.

Ví dụ tìm trong Seq:

```text
Application = 'Ioc.Api' and VehicleId = 'Q20N-01'
CommandType = 'AMEND_MISSION' and CommandStatus = 'Failed'
CommandId = 'guid-cua-lenh'
TraceId = 'ma-tra-log-hien-tren-UI'
```

Log lệnh có VehicleId/ExecutionId/CommandId, trạng thái, lý do và ElapsedMs; log request
có TraceId thống nhất với ProblemDetails và header `X-Trace-Id`. UI hiển thị mã tra log
khi API trả lỗi. SQL thành công và GET polling được lọc; Warning/Error vẫn giữ.
Các exception ngoài dự kiến có stack trace; từ chối nghiệp vụ chỉ ghi lý do.

API còn ghi file JSON `src/Ioc.Api/logs/ioc-*.clef` (tối đa 7 file × 10 MB) và hàng đợi
Seq bền vững `logs/seq-buffer*` (giới hạn 50 MB) nếu Seq tạm dừng. Thư mục này không
được commit. Log PostgreSQL server vẫn xem bằng `docker compose logs database`;
log truy vấn/lỗi EF Core của API đi vào Seq. Không ghi request body, bearer token hay
query string vào request log. Xem [tài liệu Seq](https://datalust.co/docs/getting-started).

## Đăng nhập và phân quyền

Tài khoản thuộc nhiều nhóm; quyền hiệu lực là hợp các quyền trong các nhóm. Quyền được lưu bằng Identity role claims trong PostgreSQL. Nhóm mặc định: `Viewer` (giám sát), `IncidentOperator` (tác nghiệp cảnh báo), `Planner` (quản lý tuyến), `FlightOperator` (điều hành bay) và `Admin` (toàn bộ quyền). `Planner + IncidentOperator` có thể thiết kế tuyến và xử lý cảnh báo nhưng không được bắt đầu chuyến bay nếu chưa có quyền `missions.start`.

API kiểm tra permission theo thao tác, gồm `missions.write`, `missions.assign`, `missions.start`, `executions.amend`, từng lệnh `commands.hold/resume/rth/land`, `accounts.manage`, `groups.manage` và `audit.read`. Endpoint mới chưa gán policy sẽ bị chặn mặc định. SignalR yêu cầu `devices.read`; sự kiện lịch sử lệnh chỉ gửi cho người có `commands.read`. Giao diện dùng `permissions` từ `/api/auth/me` để hiển thị màn hình và cho phép thao tác. Quyền thao tác vẫn phải kết hợp trạng thái thiết bị và preflight.

Tạo Admin đầu tiên bằng cấu hình ngoài repository, rồi khởi động API:

```powershell
dotnet user-secrets set --project src/Ioc.Api "BootstrapAdmin:UserName" "admin"
dotnet user-secrets set --project src/Ioc.Api "BootstrapAdmin:Password" "<mat-khau-rieng-12-128-ky-tu>"
```

API chỉ tạo Admin nếu chưa có Admin hoạt động; cấu hình bootstrap không đặt lại mật khẩu hoặc tự nâng quyền tài khoản đã tồn tại. Mật khẩu dùng ASP.NET Core Identity; đăng nhập sai 5 lần khóa tạm 15 phút và endpoint login giới hạn theo IP. Phiên cookie HttpOnly có thời hạn 8 giờ, các thao tác API cần CSRF token từ `/api/auth/csrf`. Môi trường Production dùng HTTPS. Không có tài khoản/mật khẩu mặc định trong code.

Màn `Tài khoản` quản lý tài khoản và gán nhiều nhóm, màn `Nhóm quyền` tạo/sửa các tập quyền; `Admin` luôn giữ toàn bộ quyền. Đổi nhóm/quyền, khóa tài khoản, đổi mật khẩu hoặc đăng xuất sẽ thu hồi phiên cũ và ngắt kết nối realtime. Luôn giữ ít nhất một Admin hoạt động. Tài khoản tự đổi mật khẩu ở trang cá nhân. Nhật ký thao tác lưu trong `audit_events`, không lưu mật khẩu, token hay request body.

Các nghiệp vụ quản trị nằm trong khu vực `/admin` với menu riêng: `/admin/accounts` (tài khoản), `/admin/groups` (nhóm quyền), `/admin/audit` (nhật ký). Khu vực này không khởi tạo dữ liệu vận hành hoặc kết nối telemetry. Mỗi mục vẫn kiểm tra permission tương ứng; `/admin` mở mục đầu tiên được cấp quyền. Trang cá nhân và đổi mật khẩu dùng `/profile` cho mọi người dùng. Các đường dẫn cũ `/accounts`, `/groups` chuyển tiếp sang địa chỉ quản trị tương ứng.

## Kho media

Mở kho từ thiết bị hoặc chuyến bay để truy xuất video giám sát đã lưu.
Trang `/media` đứng riêng, không có thanh điều hướng điều hành và không tải telemetry.
Chọn camera/UAV, ngày và khoảng giờ; chọn bản ghi hoặc mốc trên timeline để xem lại.
Hỗ trợ phát/tua bằng HTTP Range, tiếp tục qua các segment liền kề cùng camera,
tải bản ghi, gắn/gỡ liên kết chuyến bay, bảo toàn và xóa thủ công.
Kho chỉ nhận video từ bộ ghi camera; không có giao diện hoặc API tải file tùy ý lên.
Khả năng phát video phụ thuộc codec của trình duyệt; IOC giữ file gốc, chưa chuyển mã.

Máy demo dùng `infrastructure/media/recordings` trong dự án chứa video MediaMTX ghi.
PostgreSQL chỉ lưu metadata trong `media_assets`, SHA-256,
khoảng thời gian và liên kết. Container được tạo lại vẫn dùng thư mục này.

Toàn bộ dữ liệu media trên máy demo nằm trong thư mục có sẵn **`infrastructure/media`**:

```text
infrastructure/media/
  recordings\camera\<CameraId>\   Video camera để xem lại trong IOC
  recordings\uav\<VehicleId>\     Video UAV để xem lại trong IOC
  demo\manifest.json             Danh mục nguồn của tất cả video mẫu
  demo\originals\                File tải gốc, gói dữ liệu nguồn
  demo\annotations\<CameraId>\    Nhãn phân tích của video mẫu
  demo\previews\                 Ảnh kiểm tra góc quay
  demo\research\                 Tài liệu khảo sát nguồn
  demo\history\                  Thông tin các lần nhập trước
```

`demo/manifest.json` là danh mục hiện hành duy nhất; các đường dẫn trong đó tính
từ `infrastructure/media`. Khi thêm mẫu, bổ sung danh mục này và đặt file trong
cấu trúc trên, không lưu rải rác trong `.ioc-setup` hoặc ngoài dự án.
`recordings` do worker quản lý thời hạn lưu; file tải gốc và nhãn trong `demo`
không thuộc luồng tự xóa video. Thư mục `.ioc-setup` chỉ giữ công cụ và kết quả
kiểm thử. Đường dẫn video đang dùng trong DB không đổi khi sắp xếp dữ liệu mẫu.

```powershell
New-Item -ItemType Directory -Force infrastructure/media/recordings | Out-Null
docker compose up -d --build media-gateway
```

MediaMTX nhận publisher tại `rtsp://localhost:8554/uav/<VehicleId>` hoặc
`rtsp://localhost:8554/camera/<CameraId>`. ID dùng chữ ASCII, số, `_`, `-` (tối đa
100 ký tự). Không tự tạo luồng giả hoặc tự kéo camera khi chưa rõ nguồn tích hợp.
Ghi fMP4, part 1 giây, segment khoảng 5 phút (phụ thuộc keyframe), kể cả khi IOC
tạm dừng. Image MediaMTX được bổ sung BusyBox để hook chạy được trên container tối giản.

Hook hoàn tất ghi marker `.complete` cạnh MP4 bằng atomic rename. Worker IOC quét
mỗi phút và khi khởi động, kiểm tra file, tính checksum và lập chỉ mục idempotent.
File đang ghi chưa có marker nên chưa xuất hiện trong kho. Marker được giữ để đối
soát sau khởi động lại; bản ghi đã xóa giữ tombstone để tránh nhập lại.
Tự gắn chuyến bay khi segment UAV nằm hoàn toàn trong khoảng thực thi; segment
vắt qua ranh giới chuyến bay cần người vận hành đối chiếu và gắn thủ công.

Chính sách demo: video tự ghi giữ **7 ngày tính từ lúc segment kết thúc**. IOC dọn
file quá hạn, bỏ qua `IsProtected`; MediaMTX dùng `recordDeleteAfter: 0s` để không
vượt qua cờ bảo toàn. Phải bỏ bảo toàn trước khi xóa
thủ công. Không tự xóa theo dung lượng đĩa. `/admin/media-storage` hiển thị dung lượng
đĩa còn trống, file đã lập chỉ mục và bản ghi chưa sẵn sàng.

Quyền: `media.read` xem lại/tải bản ghi; `media.write` gắn/gỡ liên kết chuyến bay;
`media.manage` bảo toàn/xóa. API vẫn yêu cầu quyền đọc cùng quyền sửa tương ứng.
Admin nhận đầy đủ quyền mới. Các nhóm đã tồn tại cần quản trị viên cấp quyền qua
`/admin/groups`; không ghi đè tùy chỉnh phân quyền cũ. Đọc và thay đổi media đều
ghi `audit_events`; đường dẫn lưu trữ vật lý chỉ hiển thị cho `system.manage`.
Nội dung file được trả qua API IOC có xác thực, không mở cổng Playback ra ngoài.

Đổi vị trí lưu phải cấu hình đồng thời `MediaStorage:RootPath` của API và
`IOC_MEDIA_ROOT` của Docker Compose tới cùng thư mục. Trên Linux có thể dùng
`/mnt/ioc-video`. `MediaStorage:RecordingRetentionDays = 0` tắt hết hạn video;
`WorkerEnabled = false` tắt worker (chỉ dùng khi kiểm thử/bảo trì).
Sao lưu cả thư mục file và database. Liên kết tới chuyến bay/cảnh báo dùng `SET NULL`
nếu bản ghi nghiệp vụ bị xóa; file media vẫn giữ nguyên.

Mặc định API dùng `../../infrastructure/media` tính từ content root `src/Ioc.Api`;
Docker dùng `./infrastructure/media` tính từ thư mục chứa `compose.yaml`, nên cả
hai truy cập cùng kho trong dự án. Video, dữ liệu mẫu được loại khỏi Git và Docker
build context bằng `.gitignore` và `infrastructure/media/.dockerignore`.

Video nguồn ghi liên tục khi camera phát luồng, có thể kéo dài nhiều giờ hoặc cả ngày.
Timeline của một camera trả đầy đủ các segment trong ngày, độc lập với phân trang
danh sách; player tiếp tục qua các segment liền kề. Segment gốc không có thao tác
gắn nhãn cảnh báo. Ảnh/clip sự cố là phần trích xuất riêng có nhãn và tham chiếu
video nguồn; pipeline trích xuất và phân tích này chưa được triển khai.
Tham khảo [ghi hình MediaMTX](https://mediamtx.org/docs/features/record) và
[cấu hình hook](https://mediamtx.org/docs/references/configuration-file).

### Giám sát tổng

Mở trực tiếp `http://localhost:5173/surveillance` bằng tài khoản có quyền
`camera.read`. Đây là màn độc lập, chưa đưa vào thanh điều hướng và chưa liên kết
với vận hành UAV, gimbal, kho video hoặc xử lý sự cố.

Lưới mặc định 2 × 2, có thể tăng lên 3 × 3 hoặc 4 × 4, chọn nguồn, phóng lớn
từng ô và mở toàn màn hình. Bố cục được lưu trong trình duyệt theo tài khoản.
Nguồn được phát hiện từ MediaMTX qua `/api/surveillance/sources`, nhận cả
`camera/<CameraId>` và `uav/<VehicleId>` mà không cần truy vấn mission hoặc
danh mục thiết bị. Nguồn ngừng phát vẫn hiện trạng thái chờ trong phiên đang mở.
Luồng WebRTC/WHEP chỉ kết nối cho các ô đã chọn; nhãn LIVE dựa trên video thực
sự đang phát. Phiên xem được đóng khi bỏ nguồn hoặc rời màn hình.
Khi chưa có publisher, màn hình hiển thị trạng thái chưa có nguồn; video mẫu
trong kho không tự trở thành luồng trực tiếp. Cổng MediaMTX hiện chỉ mở trên
localhost theo cấu hình demo trong `compose.yaml`.

Để phát thử bốn nguồn RTSP từ video Việt Nam đã tải trong `infrastructure/media/demo/originals`:

```powershell
docker compose --profile demo up -d demo-cameras
```

Mở `/surveillance`, các nguồn sẽ tự xuất hiện để chọn lên lưới:

| Nguồn demo | Nội dung |
| --- | --- |
| `DEMO-LIVE-01` | Cao tốc Trung Lương |
| `DEMO-LIVE-02` | Đường nhiều làn Hà Nội, trời mưa |
| `DEMO-LIVE-03` | Ngã tư Quang Trung – Lê Trọng Tấn |
| `DEMO-LIVE-04` | Giao thông tại cầu vượt Hoàng Văn Thụ |

Các file được phát lặp ở nhịp nguồn, chuyển sang H.264, tối đa 720p/15 fps để
trình duyệt xem WebRTC. Đây là luồng mô phỏng, không phải hình ảnh hiện trường
trực tiếp; mã nguồn luôn có tiền tố `DEMO-LIVE-`. Bốn đường dẫn này không ghi
lại các vòng lặp vào kho. Dừng phát bằng `docker compose stop demo-cameras`.
Các nguồn camera/UAV khác vẫn dùng chính sách ghi hình hiện có.

## Phạm vi hiện tại

- Hiển thị danh sách nhiều UAV và Dock từ API, không hardcode thiết bị trên frontend.
- Tìm và chọn từng thiết bị làm ngữ cảnh làm việc.
- Theo dõi sức khỏe, online/offline, telemetry và thông tin định danh.
- Quản lý quan hệ cố định một UAV–một Home Dock.
- Hiển thị lệnh phù hợp với trạng thái UAV; backend kiểm tra lại trước khi nhận lệnh.
- Theo dõi riêng trạng thái command và trạng thái vật lý của UAV.
- Nhận telemetry và command event realtime qua SignalR.
- Thiết kế tuyến tuần tra trên bản đồ MapLibre bằng waypoint.
- Cấu hình độ cao, tốc độ và thời gian giữ tại từng waypoint.
- Lưu và chỉnh sửa mission draft có version, validation và ước lượng quãng đường/thời gian.
- Chạy preflight trước khi tạo execution: IOC kiểm tra thiết bị, Dock, pin dự kiến và clearance địa hình; UA simulator trả `Accepted`. Chỉ khi cả hai phía chấp nhận mới gửi mission.

Media gateway cung cấp RTSP/WebRTC, ghi hình và kho media có xác thực. Phần video wall, AI tracking phương tiện và traffic analytics vẫn là các dịch vụ riêng chưa được triển khai.

## Giả định vận hành hiện tại

- Không có khái niệm trạm trung chuyển hoặc bay chuyển tiếp giữa các Dock.
- Mỗi UAV có đúng một `HomeDockId`; mỗi Dock ghép cặp với đúng một UAV.
- Mission bắt đầu tại Home Dock, đi qua danh sách waypoint và kết thúc bằng việc quay về chính Home Dock đó.
- `RTH` luôn có nghĩa là quay về Home Dock của UAV.
- Trong simulator, `HOLD` chuyển execution sang `Paused` và dừng task bay tại vị trí hiện tại; `RESUME` tiếp tục chặng đang dở, kể cả khi UAV đang RTH. `RTH` hoặc `LAND` giữa mission sẽ chuyển execution qua `Aborting` rồi `Aborted` trước khi command mới tiếp quản UAV.
- Sau khi hoàn thành waypoint cuối, hệ thống UA/autopilot dự kiến tự kích hoạt quá trình quay về. IOC chỉ theo dõi event và trạng thái thực tế do UA trả về.

Simulator tính thời gian di chuyển từ khoảng cách Haversine, tốc độ waypoint và thay đổi độ cao. `Simulator:TimeScale` mặc định là `1`, nghĩa là thời gian mô phỏng chạy theo tỷ lệ `1:1` với thời gian thực. Một chặng dài vài kilomet vì thế có thể mất vài phút tùy tốc độ waypoint. Tốc độ thẳng đứng tạm lấy theo hồ sơ Q20N trong kịch bản demo: lên cao `8 m/s`, hạ độ cao `5 m/s`; cất cánh mặc định lên `80 m`. Tọa độ và độ cao được nội suy theo `PositionUpdateIntervalMilliseconds`; telemetry timer không tự làm trôi vị trí ngoài task bay.

## Môi trường phát triển trên Windows

Cần Node.js LTS, .NET SDK 10 và Docker Desktop dùng Linux containers/WSL 2.
Sau lần đầu cài WSL/Virtual Machine Platform, khởi động lại Windows nếu bộ cài
yêu cầu, rồi mở Docker Desktop và chờ engine sẵn sàng.

Mở `ioc-system.code-workspace` bằng VS Code để dùng cấu hình TypeScript của dự án,
solution `Ioc.slnx`, extension đề xuất và các task trong `.vscode`.
C# Dev Kit cài kèm C# và .NET Install Tool; React/TypeScript dùng hỗ trợ tích hợp
sẵn của VS Code. Các extension bổ sung phục vụ Containers, YAML và đường dẫn.

Khôi phục dependencies từ thư mục `ioc-system`:

```powershell
dotnet tool restore
dotnet restore Ioc.slnx
npm.cmd --prefix web ci
```

EF Core CLI được cố định trong `.config/dotnet-tools.json`. `global.json` chọn
SDK .NET 10 ổn định và cho phép dùng feature band mới trong cùng phiên bản 10.0.

Trong VS Code, chạy **Tasks: Run Task → IOC: Start development** để khởi động
PostgreSQL/PostGIS, MediaMTX, backend và frontend. **Ctrl+Shift+B** build cả hai
phần; task **IOC: Test backend** chạy bộ test. Có thể chạy từng phần thủ công
theo hướng dẫn bên dưới.

Sao chép `web/.env.example` thành `web/.env.local` nếu chưa có. Điền Cesium ion
token của dự án vào file này và .NET User Secrets theo phần backend; Google Maps
API key là tùy chọn. File `.env.local` được Git ignore. Thiếu Cesium token backend
thì chưa thể kiểm tra địa hình trong preflight với dữ liệu thật.

## Cấu trúc

```text
ioc-system/
├── infrastructure/    MediaMTX media gateway
├── src/Ioc.Api/       ASP.NET Core API, SignalR và UA simulator
├── web/               React + TypeScript Device Operations dashboard
└── compose.yaml       Dịch vụ hạ tầng chạy bằng Docker
```

## PostgreSQL/PostGIS

Mission definition, mission execution, vehicle command và traffic alert được lưu trong PostgreSQL. Vị trí Dock, waypoint và cảnh báo dùng cột PostGIS `geography(Point, 4326)` cùng GiST index. Simulator giữ telemetry hiện hành trong RAM để phát realtime, đồng thời lưu snapshot mới nhất của từng UAV/Dock vào PostgreSQL để khôi phục nhất quán sau restart.

Khởi động database phát triển:

```powershell
docker compose up -d database
```

API tự áp dụng EF Core migration và seed catalog UAV/Dock cùng hai cảnh báo demo khi khởi động. Connection string phát triển nằm trong `src/Ioc.Api/appsettings.json`; ở môi trường khác nên ghi đè bằng biến `ConnectionStrings__IocDatabase`.

Tạo migration mới sau khi thay đổi persistence entity:

```powershell
dotnet ef migrations add <MigrationName> --project src/Ioc.Api --output-dir Persistence/Migrations
```

Docker volume `ioc-database-data` giữ dữ liệu qua các lần restart container.

Vì task bay của simulator không tồn tại sau khi process API restart, startup hiện đánh dấu execution chưa kết thúc thành `Failed/SIMULATOR_RESTARTED` và command dở dang thành `Unknown`. Snapshot đang ở trạng thái chuyển tiếp được chuẩn hóa khi khởi động: UAV còn trên không chuyển sang `Holding`, UAV dưới đất chuyển sang `Standby`; vị trí, độ cao và pin gần nhất vẫn được giữ lại. Khi tích hợp UA thật, cơ chế này phải được thay bằng bước đối soát trạng thái từ UA.

Simulator dùng khóa riêng từng UAV cho command thông thường. `LAND` được phép ngắt RTH:
hủy tác vụ về trước khi nhận khóa, không chờ bay về xong hay chờ hết timeout tính đường.
LAND vẫn khả dụng lúc RTH đang tính đường, đang bay hoặc bị HOLD. Kết quả tính đường về
đến muộn không được tiếp quản lại UAV. Mission dài hạn không giữ khóa suốt chuyến bay;
`HOLD`/`RESUME` có khóa riêng để can thiệp khi đang bay. Các UAV khác hoạt động song song.

## RTH và kiểm tra tuyến về

LAND khẩn cấp giữ vị trí để tìm điểm đáp trước khi hạ: xét vùng đất trống có nhãn
grass/meadow/greenfield/grassland trên OSM và Home Dock còn khả dụng. Mặc định tìm trong
300 m, chừa bán kính bãi đáp 5 m, loại mặt nước, đường, đường sắt, công trình, cây và vùng
chưa xác định. Trong các điểm ứng viên được lấy mẫu, ưu tiên điểm gần nhất vượt kiểm tra
terrain, độ dốc tối đa 5°, hành lang tiếp cận, cột hạ cánh và thời gian bay còn lại; không áp
ngưỡng pin dự phòng 20% của nhiệm vụ thường cho LAND khẩn cấp. Tìm kiếm giới hạn 20 giây.
Các giới hạn nằm ở `Preflight:EmergencyLanding*`.

Điểm đã chọn được phát qua telemetry `landingTarget` và hiển thị marker **L**, đường tiếp
cận trên GIS 2D/3D; Live Monitor có `Xem điểm đáp`. UAV bay tới điểm này ở cao độ đã kiểm
tra rồi mới hạ, không hạ thẳng tại vị trí trên sông. Không có điểm đạt hoặc thiếu dữ liệu
thì command Failed và giữ vị trí, không báo Completed hay coi vùng thiếu dữ liệu là đất an toàn.
Đây là sàng lọc theo bản đồ/DEM cho simulator; OSM không xác nhận người, xe hoặc vật cản
tạm thời, không thay thế khảo sát bãi đáp và cảm biến của UAV thực.

RTH thủ công giữ UAV tại chỗ trong khi kiểm tra tuyến từ vị trí hiện tại về Home Dock.
Planner dùng chung nguồn Cesium terrain, OSM Buildings, hành lang ngang và ngưỡng clearance
với mission preflight. Nó thử tuyến thẳng, nâng độ cao để vượt địa hình/công trình trong
giới hạn `Preflight:MaximumReturnHomeAltitudeMeters`, rồi thử hành lang vòng hai phía
ở khoảng lệch 50/150/300 m, giới hạn bởi `Preflight:MaximumReturnHomeDetourMeters`.
Simulator lên độ cao đã kiểm tra tại chỗ trước khi bay qua các điểm của tuyến về.

Mission hiện tại chỉ bị abort sau khi tìm được tuyến đạt kiểm tra. Nếu dữ liệu thiếu,
quá hạn 30 giây, cột leo/hạ cánh không xác thực được hoặc không có ứng viên đạt kiểm tra,
command RTH báo `Failed`, UAV giữ vị trí và có thể thử RTH lại. Live Monitor hiển thị
trạng thái/kết quả command. Đường về tự động cuối mission cũng đi qua planner này;
RESUME một RTH sau HOLD sẽ kiểm tra và lập lại đoạn còn lại trước khi bay tiếp.

Đây là tìm kiếm hữu hạn trên dữ liệu hiện có, không phải bộ tránh va chạm được chứng nhận.
Cao độ ellipsoid của Home Dock phải đúng để kiểm tra cột hạ cánh. Với các Dock demo
đặt trên mặt đất, dừng API rồi đồng bộ cao độ từ Cesium World Terrain trước khi kiểm thử:

```powershell
dotnet run --project src/Ioc.Api -- --sync-dock-terrain
```

Lệnh dùng connection string và Cesium token như API, không khởi động simulator. Nó chặn
khi có phiên kết nối khác tới database, execution/command đang chạy hoặc snapshot UAV
còn trên không/không chắc chắn. Toàn bộ cao độ Dock và snapshot UAV ở mặt đất được cập nhật
trong một transaction; thời điểm telemetry được giữ nguyên và AMSL bị xóa vì chưa có geoid.
Các giá trị âm WGS84 ellipsoid là hợp lệ. Dock trên mái nhà cần cao độ khảo sát của vị trí
Dock, không dùng phép đồng bộ mặt đất này. Đổi connection string qua environment để áp dụng
cùng bước đồng bộ cho database kiểm thử riêng.
OSM không bảo đảm có đủ dây điện, cây, cần cẩu hay vật cản mới; tích hợp UA thật cần
giới hạn bay, dữ liệu vật cản và cơ chế failsafe của thiết bị.

## Điều chỉnh execution đang bay

GIS tự mở **Chuyến bay hiện tại** khi UAV được chọn có execution đang chạy. **Tuyến mẫu**
vẫn là ngữ cảnh riêng. Từ Live Monitor dùng **Điều chỉnh tuyến trên GIS** để giữ UAV đang xem.
Trong panel bên phải chọn **Điều chỉnh nhiệm vụ**, thêm điểm bằng click trên bản đồ 2D,
kéo marker đổi vị trí, đổi thứ tự/độ cao/tốc độ/thời gian treo hoặc xóa điểm chưa hoàn thành.
Tuyến đang áp dụng là nét xanh; bản nháp nét vàng đứt, điểm dự kiến xóa có dấu × đỏ.
Màn Mission Executions cũng cho xóa waypoint trực tiếp qua cùng API và kiểm tra.

Chỉ nút **Kiểm tra & áp dụng vào chuyến bay** mới gửi thay đổi tới UAV. Backend giữ vị trí,
kiểm tra chặng nối từ vị trí thực tế qua toàn bộ điểm còn lại, clearance terrain/OSM,
giới hạn simulator, thời gian treo và pin dự kiến bao gồm đường về. Kiểm tra lỗi/timeout
thì giữ nguyên revision cũ và tạm dừng mission. Nếu trước đó người vận hành đã HOLD,
áp dụng thành công cũng không tự RESUME. RTH/LAND được ưu tiên hơn yêu cầu chỉnh đang chờ.

`PUT /api/mission-executions/{executionId}/route` nhận `expectedRevision`, `idempotencyKey`
và danh sách waypoint có ID ổn định. Snapshot gốc và mission definition giữ nguyên;
`livePlan` chứa revision đã áp dụng, lịch sử thay đổi, điểm đã hoàn thành, điểm hiện tại,
phase và thời lượng quan sát. Revision cũ hoặc chỉnh/xóa/di chuyển điểm đã hoàn thành bị chặn.
Simulator hiện xác nhận áp dụng tại ranh giới lưu plan và đổi runtime; adapter UA thật phải
bổ sung acknowledgement/reconciliation của thiết bị trước khi công bố revision đã áp dụng.

Thời gian treo là **tổng thời lượng quan sát**: đã quan sát 20 s, đổi tổng thành 90 s thì còn 70 s.
HOLD không cộng vào thời lượng này; đổi vị trí điểm đang quan sát sẽ bắt đầu lại quan sát tại
vị trí mới. Xóa toàn bộ điểm còn lại giữ cùng execution ở `Paused/AwaitingInstructions`,
không tự hoàn thành hay RTH. Thêm điểm sau đó vẫn cần RESUME nếu execution đang bị HOLD.
Migration `AddLiveExecutionPlans` được áp dụng tự động khi API khởi động.

## Chạy media gateway

```powershell
docker compose up -d media-gateway
```

MediaMTX mở các cổng local-only cho môi trường phát triển:

- `8554/TCP`: RTSP ingest.
- `8889/TCP` và `8189/UDP`: WebRTC/WHEP.
- `9997/TCP`: Control API.
- `9998/TCP`: Prometheus metrics.

Gateway hiện chưa có nguồn video thật. Mỗi UAV dùng stream path `uav/{vehicleId}` và ở trạng thái `AwaitingSource` cho tới khi UA cung cấp RTSP pull source hoặc publish stream vào IOC. Cấu hình hiện tại chỉ dành cho máy phát triển; phải bổ sung authentication, TLS, TURN/NAT và network policy trước khi đưa vào mạng IOC.

## Chạy backend

Preflight backend lấy trực tiếp Cesium World Terrain (asset `1`) và cần một Cesium ion token có quyền `assets:read`. Không commit token vào repository. Trong môi trường phát triển, lưu bằng .NET User Secrets:

```powershell
dotnet user-secrets set "CesiumTerrain:AccessToken" "<CESIUM_ION_TOKEN>" `
  --project src/Ioc.Api/Ioc.Api.csproj
dotnet run --project src/Ioc.Api
```

Frontend đọc project token từ `web/.env.local`:

```dotenv
VITE_CESIUM_ION_TOKEN=<CESIUM_ION_TOKEN>
```

Các file `.env.local` đã được Git ignore. Nếu không cấu hình token frontend,
CesiumJS dùng evaluation token đi kèm thư viện; token này chỉ phù hợp demo và
có quota, thời hạn do Cesium quy định.

Backend lấy mẫu cao độ ellipsoid dọc tuyến, mặc định mỗi `50 m`, rồi kiểm tra clearance địa hình tối thiểu `30 m`. Công trình được đọc từ PostGIS, không gọi Overpass/OSM trong preflight, điều chỉnh tuyến, RTH hoặc LAND. Tuyến được lấy mẫu mỗi `5 m`, mở rộng hành lang ngang `5 m` và yêu cầu clearance trên công trình tối thiểu `15 m`. Kết quả OSM chỉ mang tính hỗ trợ vì không đảm bảo có đủ cây cối, dây điện, cần cẩu hoặc vật cản tạm thời.

### Dữ liệu công trình lưu trong PostGIS

`BuildingDataSyncWorker` đồng bộ mỗi 24 giờ từ OSM Map API, có gzip. Vùng mặc định gồm đường trục Pháp Vân–Cầu Giẽ tới nút Đại Xuyên trong `Data/phap-van-cau-gie.geojson`, hành lang mỗi bên `CorridorBufferMeters = 1000 m`, và vùng Dock demo trong `AdditionalAreas`. GeoJSON ghi nguồn OSM/OSRM, ngày lấy và phạm vi sử dụng; đây là đường xác định vùng đồng bộ, không phải tuyến bay. Vùng gồm 313 ô, không tải toàn bộ hình chữ nhật bao quanh cao tốc. `South/West/North/East` giới hạn vùng truy vấn mặc định; bỏ `CorridorGeoJson` nếu muốn đồng bộ toàn bộ hình chữ nhật đó.

Mỗi đợt chia thành các ô 0.005° để tránh giới hạn kích thước của nguồn, nên **một đợt/ngày gồm nhiều HTTP request**, không phải một request duy nhất. Timeout `OsmBuildings:RequestTimeoutSeconds` mặc định 30 giây chỉ áp dụng cho tác vụ đồng bộ.

`stored_buildings` lưu footprint PostGIS, chiều cao, cờ ước lượng và cao độ mặt đất ellipsoid lấy từ terrain thực tế. `building_dataset_tiles` lưu vùng phủ, thời điểm đồng bộ/thử tải, lỗi gần nhất và bản OSM dùng chọn điểm đáp. Thay dữ liệu mỗi ô trong một transaction; tải lỗi giữ bản hoàn chỉnh trước đó. Thời điểm đã thử được lưu DB, restart API không tải lại các ô đã thử trong 24 giờ. Nếu API tắt thì tác vụ chạy bù khi khởi động lại. Đồng bộ thủ công để tải lần đầu hoặc thử lại ngay:

```powershell
dotnet run --project src/Ioc.Api -- --sync-building-data
```

Lệnh này áp dụng migration và đồng bộ dữ liệu, không khởi động simulator. Các tiến trình đồng bộ dùng chung khóa PostgreSQL để tránh chạy chồng. Kiểm tra bay yêu cầu các ô chứa điểm lấy mẫu và buffer an toàn dọc hành trình, không yêu cầu các ô không liên quan bên trong hình chữ nhật bao quanh tuyến. Thiếu ô cần thiết hoặc dữ liệu quá `BuildingData:MaximumAgeHours` (mặc định 48 giờ) vẫn chặn kiểm tra bay; không tự gọi nguồn ngoài và không coi vùng thiếu dữ liệu là không có vật cản. Ô đã đồng bộ thành công nhưng không có công trình vẫn là vùng phủ hợp lệ.

GIS 2D/3D lấy cùng dữ liệu qua `GET /api/gis/buildings`, bật/tắt bằng nút `Công trình DB`; giao diện hiển thị thời gian đồng bộ và cảnh báo thiếu/quá hạn dữ liệu. Truy vấn không có bounds trả dữ liệu của hành lang cấu hình và các vùng bổ sung; `complete` chỉ nói về các ô đó, kèm `requiredTiles`/`synchronizedTiles`. API nhận thêm đủ bốn tham số `south/west/north/east` nếu cần truy vấn một vùng chữ nhật nhỏ. Nền bản đồ, ảnh Google và Cesium terrain vẫn dùng nhà cung cấp tương ứng; dữ liệu công trình đã được tách khỏi các nguồn hiển thị đó.

Kiểm thử PostGIS dùng database riêng có `_e2e_` trong tên: đặt biến `IOC_TEST_DATABASE` thành connection string của database đó rồi chạy `dotnet test`. Không đặt biến này thành database ứng dụng.

Pin được dự tính từ thời gian bay còn lại do telemetry cung cấp, thời lượng mission, thời gian cất/hạ cánh và mức dự phòng `20%`. Các ngưỡng nằm trong section `Preflight` của `appsettings.json`.

Backend mặc định chạy tại `http://localhost:5080`.

Trong môi trường Development, tài khoản có `system.manage` có thể đưa UAV/Dock simulator về seed ban đầu mà không xóa lịch sử mission/command. Gọi bằng phiên đăng nhập hợp lệ và CSRF token:

```http
POST /api/dev/simulator/reset
X-CSRF-TOKEN: <token từ GET /api/auth/csrf>
Cookie: <cookie phiên đăng nhập>
```

Chạy test backend:

```powershell
dotnet test tests/Ioc.Api.Tests/Ioc.Api.Tests.csproj
```

## Chạy frontend

```powershell
cd web
npm install
npm run dev
```

Frontend mặc định chạy tại `http://localhost:5173` và proxy `/api`, `/hubs` sang backend.

Các màn hình có route độc lập:

- `/devices`: inventory, telemetry và điều khiển UAV/Dock.
- `/monitor`: theo dõi video và trạng thái UAV.
- `/missions`: GIS, cảnh báo và thiết kế tuyến bay.
- `/executions`: lần thực thi mission đang chạy và lịch sử.

Realtime inventory được quản lý tại `OperationsProvider`; chuyển màn hình không tạo thêm kết nối SignalR. Mỗi màn hình được lazy-load thành bundle riêng.

## API hiện có

- `GET /api/health`
- `GET /api/vehicles`
- `GET /api/vehicles/{vehicleId}`
- `GET /api/vehicles/{vehicleId}/telemetry`
- `GET /api/vehicles/{vehicleId}/video-session`
- `GET /api/vehicles/{vehicleId}/commands/available`
- `POST /api/vehicles/{vehicleId}/commands`
- `POST /api/vehicles/{vehicleId}/missions/preflight`
- `GET /api/docks`
- `GET /api/docks/{dockId}`
- `GET /api/docks/{dockId}/telemetry`
- `GET /api/commands?vehicleId={vehicleId}`
- `GET /api/traffic-alerts?status={status}&type={type}&severity={severity}`
- `GET /api/traffic-alerts/{alertId}`
- `POST /api/traffic-alerts`
- `PUT /api/traffic-alerts/{alertId}`
- `PATCH /api/traffic-alerts/{alertId}/status`
- `GET /api/missions?vehicleId={vehicleId}`
- `GET /api/missions/{missionId}`
- `POST /api/missions/validate`
- `POST /api/missions`
- `PUT /api/missions/{missionId}`
- `DELETE /api/missions/{missionId}`
- `POST /api/missions/{missionId}/set-active`
- `POST /api/missions/{missionId}/unset-active`
- `GET /api/vehicles/{vehicleId}/active-mission`
- `POST /api/vehicles/{vehicleId}/missions/start`
- `GET /api/mission-executions?vehicleId={vehicleId}`
- `GET /api/mission-executions/{executionId}`
- `GET /api/vehicles/{vehicleId}/active-mission-execution`
- SignalR hub: `/hubs/telemetry`

Ví dụ gửi lệnh:

```json
{
  "type": "HOLD",
  "idempotencyKey": "q20n-02-hold-001"
}
```

HTTP `202 Accepted` chỉ xác nhận IOC đã tiếp nhận yêu cầu. UI cập nhật trạng thái lệnh từ `commandStatusChanged` và cập nhật trạng thái thiết bị từ `telemetryUpdated`; không suy ra UAV đã hoàn thành thao tác chỉ từ HTTP status.

## Mission Definition và Mission Execution

`MissionDefinition` là tuyến bay được thiết kế và quản lý phiên bản. `MissionExecution` là một lần UAV thực hiện đúng snapshot waypoint của một phiên bản tuyến. Một definition có thể sinh nhiều execution; thay đổi definition sau này không làm thay đổi lịch sử lần bay cũ.

Tab `Mission Executions` hiển thị các lần bay đang hoạt động và lịch sử, bao gồm UAV, loại nhiệm vụ, trạng thái, waypoint hiện tại, tiến độ, thời gian và thông tin lỗi. Mission execution và snapshot waypoint được lưu trong PostgreSQL; restart API không làm mất lịch sử.

## Mission Planner

Chọn tab `GIS & Planner`, chọn UAV rồi bật chế độ `Waypoint` và nhấn lên bản đồ. Tuyến hiển thị là vòng khép kín:

Màn hình này đồng thời là GIS Operations Map, hiển thị vị trí realtime của UAV, toàn bộ Dock và các `TrafficAlert`. Người vận hành có thể bật/tắt từng layer, chọn marker cảnh báo để xem thông tin và dùng `Tạo tuyến xử lý sự cố` để khởi tạo một mission `IncidentResponse` tại vị trí cảnh báo. Cảnh báo và mission vẫn độc lập, không lưu quan hệ trực tiếp.

Để ghi nhận sự cố thủ công, chọn `+ Cảnh báo`, nhấn vị trí trên bản đồ, kéo marker nếu cần rồi nhập loại sự cố, mức độ nghiêm trọng và thông tin đường. Cảnh báo được tạo với nguồn `Manual`, trạng thái ban đầu `New` và xuất hiện ngay trên lớp cảnh báo.

```text
Home Dock → Waypoint 1 → ... → Waypoint N → Home Dock
```

Map đang dùng raster tile OpenStreetMap cho môi trường phát triển và cần Internet để tải nền bản đồ. Trước khi triển khai IOC thật cần chọn tile provider hoặc hạ tầng bản đồ nội bộ phù hợp với giấy phép, tải và yêu cầu mạng.

Planner có hai chế độ xem dùng chung dữ liệu tọa độ WGS84:

- `2D` dùng MapLibre để vẽ và chỉnh sửa waypoint.
- `3D` dùng CesiumJS để kiểm tra không gian tuyến, UAV, Dock và cảnh báo. Chế độ này hiện chỉ để xem, không chỉnh sửa waypoint.

Chế độ 3D ghép Google imagery với footprint công trình từ PostGIS, dựng theo cao độ mặt đất và đỉnh công trình ellipsoid đã lưu. Nếu Google không tải được, ứng dụng hiển thị công trình trên Cesium World Terrain. Sao chép `web/.env.example` thành `web/.env.local` rồi cấu hình `VITE_CESIUM_ION_TOKEN`. Có thể dùng trực tiếp Google Map Tiles API bằng `VITE_GOOGLE_MAPS_API_KEY`, nhưng Google Cloud project phải bật billing và Map Tiles API. Không commit các token/key này vào repository.

### Cao độ dùng chung

Toàn hệ thống dùng **cao độ tuyệt đối WGS84 ellipsoid**, đơn vị mét: Dock, telemetry UAV,
waypoint, terrain và đỉnh công trình. UI chỉ có trường **Cao độ tuyệt đối (m)**, không cho
chọn hệ quy chiếu. `AltitudeMeters` là cao độ tuyệt đối; `AltitudeReference` chỉ còn là metadata
cố định `Wgs84Ellipsoid`. Client không gửi metadata này thì waypoint mặc định cũng là ellipsoid.
API từ chối các mốc tương đối/MSL cho lệnh và tuyến mới. Cesium đặt trực tiếp cao độ đã nhập,
không cộng cao độ Dock hoặc terrain lần nữa. Giá trị âm là hợp lệ.

Ellipsoid không phải mực nước biển: địa hình và Dock trên mặt đất vẫn có thể mang cao độ
ellipsoid âm. Dock demo được đồng bộ từ Cesium World Terrain tại chính tọa độ Dock bằng
`--sync-dock-terrain`, không đặt một cao độ giả để ép số dương.
Database mới cũng lấy mẫu terrain khi tạo Dock demo; nếu không lấy được dữ liệu thì không
tạo Dock với cao độ mặc định. Dock đã lưu chỉ thay đổi cao độ qua thao tác đồng bộ chủ động.

Ví dụ Dock ở 10 m, UAV/waypoint ở 80 m thì chênh cao so với Dock là 70 m. Đỉnh công trình
được chuẩn hóa bằng cao độ terrain cộng chiều cao công trình từ OSM; preflight so sánh cao độ
UAV với cao độ tuyệt đối của terrain/đỉnh công trình. Clearance là khoảng cách, không phải
một hệ cao độ khác. Giới hạn cao độ simulator hiện tại là -1000 đến 500 m ellipsoid, ngoài ra
phải vượt kiểm tra clearance, pin và các điều kiện bay.

`TakeoffAltitudeMeters`, `ReturnToHomeAltitudeMeters` và `MaximumReturnHomeAltitudeMeters`
trong cấu hình cũng là cao độ tuyệt đối. Cất cánh có thể nâng đích lên để bảo đảm clearance
tối thiểu tại Dock; RTH chỉ nâng cao độ hoặc tìm đường vòng sau preflight. Hạ tại Home Dock
kết thúc ở cao độ ellipsoid của Dock, không phải 0 m.

Với database đã có dữ liệu tương đối, dừng API và chạy một lần trước khi khởi động lại:

```powershell
dotnet run --project src/Ioc.Api -- --normalize-altitudes
```

Lệnh chuyển waypoint tuyến mẫu, snapshot execution, live plan/lịch sử revision và snapshot UAV
trong một transaction. Tương đối Home được cộng đúng cao độ Dock đã đồng bộ; tương đối terrain
được lấy mẫu Cesium tại vị trí waypoint. Dữ liệu đã là ellipsoid được giữ nguyên nên chạy lại
không cộng cao độ lần hai. MSL không được đoán sang ellipsoid: nếu gặp sẽ hủy toàn bộ transaction
và yêu cầu dữ liệu geoid. Các enum cũ chỉ giữ để đọc dữ liệu lịch sử phục vụ chuyển đổi.
API kiểm tra dữ liệu cũ trước khi chạy simulator. Adapter UA thực sau này phải chuẩn hóa cao độ
về ellipsoid tại biên tích hợp, không đưa lựa chọn datum trở lại UI.

Mỗi UAV có tối đa một tuyến được gắn (`Active`), hoặc chưa gắn tuyến nào.

Chỉ tuyến Draft được chỉnh sửa. Nút `Gỡ tuyến khỏi UAV` đưa tuyến về Draft, UAV có thể chưa
gắn tuyến nào. Sau khi sửa và lưu, chọn `Gắn tuyến cho UAV` rồi mới bắt đầu. Gắn tuyến khác
tự đưa tuyến trước về Draft; tuyến Inactive cũ có nút `Chuyển về bản nháp`. Lưu thay đổi tăng
phiên bản cho lần bay tiếp theo; nút Lưu chỉ sáng khi nội dung khác bản lưu. Phải gỡ tuyến khỏi
UAV trước khi xóa; UI khóa nút Xóa và API từ chối xóa tuyến Active. Nút `Xóa tuyến` gỡ tuyến khỏi danh sách lập kế hoạch,
giữ dữ liệu tham chiếu của lịch sử và chuyến bay đang chạy. Sửa chuyến bay hiện tại dùng
`Điều chỉnh tuyến trên GIS` từ Live Monitor.

Trên GIS, lưu và gắn tuyến rồi chọn `Bắt đầu nhiệm vụ`; IOC chạy preflight trước khi
xác nhận và kiểm tra lại ở backend lúc bắt đầu. Sau đó GIS hiển thị chuyến bay hiện tại,
không tự chuyển sang camera.
Start đối chiếu tuyến đang thiết lập với ID/phiên bản tuyến đã gắn; thay đổi gắn tuyến trong
lúc preflight làm yêu cầu bắt đầu bị từ chối. Gỡ/gắn tuyến không đổi snapshot chuyến bay đang chạy.
Live Monitor dành cho theo dõi camera và can thiệp chuyến bay
bằng LAND/HOLD/RESUME/RTH theo quyền backend. Trang Thiết bị mở GIS khi UAV ở mặt đất,
mở Live Monitor khi đang bay, giữ đúng UAV đã chọn. Simulator lấy tuyến `Active`, bay lần
lượt qua waypoint rồi tự quay về Home Dock.

## Điểm thay thế khi có tài liệu UA

`IUaGateway` là ranh giới tích hợp. Khi nhận API/SDK/ICD thật, thay `SimulatedUaGateway` bằng adapter UA nhưng giữ nguyên domain/API của Device Operations nếu có thể.
