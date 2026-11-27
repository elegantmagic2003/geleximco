# IOC System

IOC demo phục vụ giám sát và điều hành UAV/Dock, GIS, cảnh báo và video giao thông. Backend hiện dùng **simulator**, chưa kết nối giao thức điều khiển/telemetry thật của United Aircraft (UA). Giám sát tổng và kho video đã có MediaMTX; nguồn demo là file phát lặp.

## Tài liệu dự án

- **[Đặc tả hệ thống hiện tại](docs/dac-ta-he-thong.md)**: nghiệp vụ, trạng thái, màn hình, nhóm/quyền, danh mục API, dữ liệu, tiêu chí kiểm chứng và phần chưa triển khai. Đối chiếu code ngày 27/11/2026.
- [Tổng quan IOC](../IOC-system-overview.md): trang dẫn tài liệu và ranh giới tích hợp UA.
- README này dành cho cài đặt, chạy, cấu hình và xử lý môi trường; nghiệp vụ được mô tả tập trung trong đặc tả.

Các giá trị mô phỏng không phải thông số thiết bị hoặc ICD được UA xác nhận. Lịch tuần tra tự động, chuyển quyền IOC–MQ20, điều khiển gimbal và phân tích AI chưa có luồng triển khai hoàn chỉnh.

## Môi trường phát triển

Cần .NET SDK 10, Node.js LTS, Docker Desktop dùng Linux containers/WSL 2. Mở [ioc-system.code-workspace](ioc-system.code-workspace) trong VS Code hoặc mở thư mục này. Extension đề xuất và task nằm trong `.vscode`; không cần mở backend/frontend thành hai workspace riêng.

Từ thư mục `ioc-system`:

```powershell
dotnet tool restore
dotnet restore Ioc.slnx
npm.cmd --prefix web ci
```

`global.json` chọn .NET 10; `.config/dotnet-tools.json` cố định EF CLI. Nếu PowerShell chặn `npm.ps1`, dùng `npm.cmd` như các lệnh bên dưới.

## Cấu hình lần đầu

Không commit mật khẩu/token. Backend dùng .NET User Secrets hoặc environment; frontend dùng `web/.env.local` đã được Git ignore.

```powershell
dotnet user-secrets set "BootstrapAdmin:UserName" "admin" --project src/Ioc.Api
dotnet user-secrets set "BootstrapAdmin:Password" "<MAT_KHAU_MANH_12_DEN_128_KY_TU>" --project src/Ioc.Api
dotnet user-secrets set "CesiumTerrain:AccessToken" "<CESIUM_ION_TOKEN>" --project src/Ioc.Api
```

Bootstrap chỉ tạo Admin nếu chưa có Admin hoạt động; không đặt lại mật khẩu hoặc nâng quyền một tài khoản đã tồn tại. API quản trị không tạo/cấp/gỡ nhóm Admin. Không có mật khẩu Admin mặc định trong code.

Sao chép file mẫu nếu chưa có cấu hình frontend:

```powershell
if (-not (Test-Path -LiteralPath web/.env.local)) {
    Copy-Item -LiteralPath web/.env.example -Destination web/.env.local
}
```

Điền `VITE_CESIUM_ION_TOKEN` trong file mới. `VITE_GOOGLE_MAPS_API_KEY` là lựa chọn bổ sung cho Google Map Tiles, không bắt buộc để mở bản đồ 2D. Biến `VITE_*` nằm trong bundle trình duyệt, không dùng để giữ bí mật cấp backend. Terrain backend cần token có quyền đọc asset Cesium World Terrain; DB mới cần tải terrain để tạo Dock demo đúng cao độ.

Các biến backend tương ứng có dạng `BootstrapAdmin__Password`, `CesiumTerrain__AccessToken`, `ConnectionStrings__IocDatabase`. Xem mặc định không chứa bí mật môi trường tại [appsettings.json](src/Ioc.Api/appsettings.json).

## Chạy hệ thống

Mở Docker Desktop và chờ engine sẵn sàng:

```powershell
docker compose up -d --wait
```

Sau đó chạy hai terminal tại thư mục dự án:

```powershell
dotnet watch --project src/Ioc.Api run
```

```powershell
npm.cmd --prefix web run dev
```

Hoặc dùng **Tasks: Run Task → IOC: Start development** trong VS Code. `Ctrl+Shift+B` build hai phần. Task test thông thường không tự tạo DB kiểm thử.

| Thành phần | Địa chỉ/cổng local |
|---|---|
| Frontend | `http://localhost:5173` |
| API | `http://localhost:5080` |
| PostgreSQL/PostGIS | `127.0.0.1:5432`, DB `ioc`, schema `public` |
| Seq | `http://localhost:5341` |
| MediaMTX RTSP ingest | TCP `8554` |
| MediaMTX WebRTC/WHEP | HTTP `8889`, ICE UDP `8189` |
| MediaMTX Control API / metrics | HTTP `9997` / `9998` |

Vite proxy `/api` và `/hubs` tới API. CORS/WebRTC demo đang cấu hình origin `http://localhost:5173`; đổi host/port cần cập nhật cấu hình liên quan. Cổng Docker chỉ bind loopback; cấu hình gateway/Seq demo không dùng để mở trực tiếp ra LAN/Internet.

API tự áp dụng migration, seed catalog UAV/Dock và cảnh báo khi cần. Không tự tạo tuyến để bắt đầu bay. Dữ liệu PostgreSQL nằm trong volume `ioc-database-data`, Seq trong `ioc-seq-data`; không dùng `docker compose down -v` nếu cần giữ chúng.

## Các màn hình

| Route | Mục đích |
|---|---|
| `/devices` | Thiết bị và telemetry; mở ngữ cảnh GIS/Live Monitor của UAV |
| `/missions` | GIS, cảnh báo, thiết kế/gắn tuyến, bắt đầu và chỉnh mission |
| `/monitor` | Theo dõi và can thiệp chuyến bay một UAV; video hiện chưa nối gateway trong trang này |
| `/executions` | Execution hiện tại/lịch sử và waypoint đang thực thi |
| `/surveillance` | Giám sát tổng độc lập, lưới WebRTC mặc định 2×2, hỗ trợ 3×3/4×4 |
| `/media` | Truy xuất video giám sát đã lưu; không có upload file tùy ý |
| `/admin` | Tài khoản, nhóm quyền, audit và thống kê storage theo quyền |
| `/profile` | Thông tin cá nhân và đổi mật khẩu |

Menu điều hành chỉ có 4 màn đầu. Giám sát tổng và kho media là trang riêng, không dùng thanh điều hướng điều hành. API quyết định quyền thao tác và lệnh khả dụng; mở được một màn không đồng nghĩa có toàn bộ quyền trên màn đó.

## Chuẩn bị địa hình và công trình

Toàn hệ thống dùng cao độ tuyệt đối **WGS84 ellipsoid**, không có lựa chọn datum trên UI. Cao độ âm có thể hợp lệ. Dock demo mới được lấy cao độ terrain tại lúc khởi tạo; Dock đã lưu không tự thay cao độ mỗi lần mở API.

Nếu cần đồng bộ lại Dock đã tồn tại, **dừng API và bảo đảm không còn chuyến bay/lệnh hoạt động hoặc UAV trên không**:

```powershell
dotnet run --project src/Ioc.Api -- --sync-dock-terrain
```

Lệnh chỉ cập nhật cao độ và snapshot mặt đất theo kiểm tra của công cụ, không chạy simulator. Dock trên mái phải dùng cao độ khảo sát; không dùng đồng bộ mặt đất để thay thế. Database cũ còn datum tương đối cần chuyển đổi có kiểm soát:

```powershell
dotnet run --project src/Ioc.Api -- --normalize-altitudes
```

Công cụ không đoán MSL sang ellipsoid khi thiếu geoid. Luôn backup DB trước chuyển đổi dữ liệu cũ.

Công trình được lưu bền trong PostGIS. Cấu hình `BuildingData` hiện dùng hành lang Pháp Vân–Cầu Giẽ từ GeoJSON, buffer 1000 m và vùng demo bổ sung; không còn chỉ vùng nhỏ 2,2×2,6 km. Đồng bộ chủ động:

```powershell
dotnet run --project src/Ioc.Api -- --sync-building-data
```

Worker bình thường kiểm tra mỗi 5 phút và chỉ thử tile đến hạn 24 giờ. Một lượt gồm nhiều tile/request, không phải một request cho cả ngày. Nguồn tải là OSM Map API. Khi chuẩn bị/chỉnh mission, RTH hoặc LAND, công trình được đọc từ DB, không gọi Overpass/OSM trực tiếp. Thiếu tile hoặc dữ liệu quá 48 giờ theo mặc định sẽ chặn kiểm tra bay; đồng bộ lỗi giữ dữ liệu thành công gần nhất.

Terrain Cesium và bản đồ nền vẫn có thể cần Internet. Xem quy tắc preflight, pin, RTH và LAND trong [đặc tả](docs/dac-ta-he-thong.md); không khắc phục lỗi thiếu dữ liệu bằng cách bỏ kiểm tra an toàn.

## Media và nguồn demo

Media dùng thống nhất thư mục `infrastructure/media`:

```text
infrastructure/media/
├── mediamtx.yml
├── demo/originals/          File nguồn demo
└── recordings/
    ├── camera/<sourceId>/   Video camera đã ghi
    └── uav/<vehicleId>/     Video UAV đã ghi
```

File media không nằm trong DB. PostgreSQL lưu metadata tại `media_assets`; IOC quét marker segment hoàn tất, tính SHA-256 và lập chỉ mục. Mặc định retention 7 ngày, bản bảo toàn không tự xóa. MediaMTX không tự xóa segment để tránh làm mất bản được bảo toàn; worker IOC quản lý retention. Video đang ghi chưa xuất hiện như segment hoàn tất.

Khởi động 4 nguồn demo nếu đã có file nguồn trong `demo/originals`:

```powershell
docker compose --profile demo up -d demo-cameras
```

Các path `camera/DEMO-LIVE-01..04` phát lặp và không ghi lại. Nguồn UAV dùng `uav/{vehicleId}`, camera cố định dùng `camera/{sourceId}`. Cấu hình hiện chờ publisher RTSP; không tự kéo một địa chỉ camera chưa được khai báo. Giám sát tổng lấy danh sách nguồn trực tiếp từ gateway và dùng WHEP để phát trên trình duyệt.

Đổi storage cần cấu hình đồng thời `MediaStorage:RootPath` của backend và `IOC_MEDIA_ROOT` của Compose tới cùng dữ liệu. Đặt `MediaStorage:RecordingRetentionDays = 0` để tắt hết hạn. Không chuyển/xóa dữ liệu ghi hình đang dùng khi chỉ muốn đổi cấu hình.

## Log và audit

Seq chạy cùng Compose. Tạo retention/signal mặc định cho môi trường local:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File infrastructure/logging/Initialize-Seq.ps1
```

Tra cứu bằng `TraceId` mà UI/ProblemDetails/header `X-Trace-Id` trả về, hoặc `VehicleId`, `ExecutionId`, `CommandId`. Ví dụ:

```text
Application = 'Ioc.Api' and VehicleId = 'Q20N-01'
CommandType = 'AMEND_MISSION' and CommandStatus = 'Failed'
TraceId = 'ma-tra-log'
```

API còn lưu `src/Ioc.Api/logs/ioc-*.clef` (tối đa 7 file × 10 MB), buffer Seq tối đa 50 MB. Log PostgreSQL server xem bằng `docker compose logs database`; lỗi EF của API đi vào log ứng dụng.

Audit DB ghi sau khi request hoàn tất, dành cho đăng nhập thành công, thao tác thay đổi dữ liệu của tài khoản hợp lệ và tải media. Request thiếu quyền, sai CSRF, rate limit, polling, validate/preflight và phát video không tạo audit. Log bảo mật 4xx hiện dùng ngân sách chung **một dòng/phút/tiến trình**, xuất khi có request mới; phương án tổng hợp mỗi 10 giây chưa được triển khai. Chi tiết HTTP 4xx ở mức Debug; lỗi server và lỗi nghiệp vụ vẫn được xử lý qua logger tương ứng.

Audit không lưu mật khẩu/token/body. Nếu ghi audit sau nghiệp vụ lỗi, hệ thống ghi Critical; thao tác đã hoàn thành không bị đảo ngược. Đây chưa phải audit bất biến hoặc audit nằm chung transaction với toàn bộ nghiệp vụ.

## Build và kiểm thử

```powershell
dotnet build Ioc.slnx
npm.cmd --prefix web run build
dotnet test tests/Ioc.Api.Tests/Ioc.Api.Tests.csproj
```

Không đặt `IOC_TEST_DATABASE` thì các test PostGIS được bỏ qua. Để kiểm tra đầy đủ, tạo DB **dùng riêng**, tên chứa `_e2e_`; tuyệt đối không dùng DB `ioc`:

```powershell
docker exec ioc-database createdb -U ioc ioc_e2e_local
$env:IOC_TEST_DATABASE = 'Host=127.0.0.1;Port=5432;Database=ioc_e2e_local;Username=ioc;Password=ioc_dev_password'
dotnet test tests/Ioc.Api.Tests/Ioc.Api.Tests.csproj
Remove-Item Env:IOC_TEST_DATABASE
```

Chỉ xóa `ioc_e2e_local` sau khi đã xác nhận đó là DB vừa tạo dành cho test. Một số integration test khởi tạo API và cần môi trường terrain/token như cấu hình thực tế. Các lớp test dùng chung DB được xếp cùng collection để không chạy migration/seed song song.

Lượt kiểm chứng gần nhất trước khi viết lại tài liệu: **110/110 backend test đạt trên DB trống**; frontend đã build và kiểm tra các tình huống quyền điều khiển trên trình duyệt. Đây là kết quả simulator/demo, không phải nghiệm thu UA thật.

## Cấu trúc và thay đổi

```text
docs/                  Đặc tả nghiệp vụ/API và giới hạn hiện tại
src/Ioc.Api/           Backend, domain, service, security, persistence, simulator
web/src/               Frontend và các màn hình
tests/Ioc.Api.Tests/   Unit/integration test backend
infrastructure/        Media gateway, storage demo và cấu hình Seq
compose.yaml           PostgreSQL/PostGIS, Seq, MediaMTX, profile nguồn demo
```

Tạo migration sau khi sửa persistence:

```powershell
dotnet ef migrations add <MigrationName> --project src/Ioc.Api --output-dir Persistence/Migrations
```

Khi nhận tài liệu UA, đối chiếu hợp đồng với `IUaGateway` và phần tích hợp còn thiếu trong đặc tả. Không thay simulator bằng adapter thật rồi giữ nguyên giả định restart, ACK, độ cao hoặc quyền điều khiển mà chưa xác nhận với UA.
