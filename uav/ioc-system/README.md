# IOC Device Operations MVP

Phần mềm thử nghiệm để quản lý đội UAV và Dock tại IOC. Dự án đang dùng simulator nội bộ; chưa tích hợp API, SDK, telemetry hay video stream thật của United Aircraft.

> Đây là khung tham khảo trong khi chưa có specification/ICD chính thức từ UA. Các model, trạng thái và quy tắc lệnh hiện tại không được xem là hợp đồng tích hợp thật.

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

Media gateway hiện mới cung cấp nền RTSP/WebRTC và trạng thái stream theo UAV. Phần video wall, AI tracking phương tiện và traffic analytics vẫn là các dịch vụ riêng chưa được triển khai.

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

Simulator dùng khóa riêng cho từng UAV trong toàn bộ thời gian thực thi một command. Request command tiếp theo của cùng UAV phải chờ command trước kết thúc rồi mới được kiểm tra và tiếp nhận; các UAV khác vẫn hoạt động song song. Mission dài hạn không giữ khóa suốt chuyến bay để IOC vẫn có thể gửi lệnh can thiệp. `HOLD`/`RESUME` là interrupt command nên có đường khóa riêng, cho phép tạm dừng cả một RTH đang chạy mà không chờ RTH kết thúc.

## RTH và kiểm tra tuyến về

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
Cao độ ellipsoid của Home Dock phải đúng để kiểm tra cột hạ cánh; seed demo hiện dùng
giá trị 0 nên có thể cần hiệu chỉnh trước khi dùng dữ liệu địa hình thật.
OSM không bảo đảm có đủ dây điện, cây, cần cẩu hay vật cản mới; tích hợp UA thật cần
giới hạn bay, dữ liệu vật cản và cơ chế failsafe của thiết bị.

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

Backend lấy mẫu cao độ ellipsoid dọc tuyến, mặc định mỗi `50 m`, rồi kiểm tra clearance địa hình tối thiểu `30 m`. Kiểm tra công trình lấy footprint và độ cao từ OpenStreetMap qua Overpass; nếu Overpass lỗi thì fallback sang OSM Map API cho vùng tuyến bay nhỏ. Tuyến được lấy mẫu mỗi `5 m`, mở rộng hành lang ngang `5 m` và yêu cầu clearance trên công trình tối thiểu `15 m`. Kết quả OSM chỉ mang tính hỗ trợ vì không đảm bảo có đủ cây cối, dây điện, cần cẩu hoặc vật cản tạm thời.

Pin được dự tính từ thời gian bay còn lại do telemetry cung cấp, thời lượng mission, thời gian cất/hạ cánh và mức dự phòng `20%`. Các ngưỡng nằm trong section `Preflight` của `appsettings.json`.

Backend mặc định chạy tại `http://localhost:5080`.

Trong môi trường Development có thể đưa toàn bộ UAV/Dock simulator về seed ban đầu mà không xóa lịch sử mission/command:

```powershell
Invoke-RestMethod -Method Post http://localhost:5080/api/dev/simulator/reset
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
- `POST /api/missions/{missionId}/set-active`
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

Chế độ 3D ghép Google Photorealistic/terrain imagery với Cesium OSM Buildings. Google hiện chưa công bố 3D surface coverage tại Việt Nam nên riêng Google Tiles thường chỉ cho ảnh phủ trên địa hình; OSM Buildings bổ sung footprint công trình cùng độ cao thật hoặc `estimatedHeight`. Nếu Google không tải được, ứng dụng vẫn giữ OSM Buildings trên Cesium World Terrain. Token đánh giá đi kèm CesiumJS chỉ phù hợp để phát triển nhanh; để demo ổn định, sao chép `web/.env.example` thành `web/.env.local` rồi cấu hình `VITE_CESIUM_ION_TOKEN`. Có thể dùng trực tiếp Google Map Tiles API bằng `VITE_GOOGLE_MAPS_API_KEY`, nhưng Google Cloud project phải bật billing và Map Tiles API. Không commit các token/key này vào repository.

### Quy ước độ cao

Tọa độ ngang của UAV, Dock, waypoint và cảnh báo dùng longitude/latitude WGS84. Độ cao luôn phải đi kèm `AltitudeReference`, không được suy đoán chỉ từ một số `AltitudeMeters`:

- `RelativeToHome`: cao hơn vị trí Home Dock; là mặc định tương thích với dữ liệu mission hiện tại.
- `RelativeToTerrain`: độ cao AGL so với địa hình ngay dưới UAV.
- `MeanSeaLevel`: độ cao MSL/AMSL.
- `Wgs84Ellipsoid`: độ cao ellipsoid, phù hợp với tọa độ 3D GeoJSON/Cesium và một số API thiết bị.

`DockSummary.EllipsoidHeightMeters` lưu độ cao tuyệt đối của Dock. Telemetry có thể đồng thời chứa độ cao tương đối, ellipsoid, AMSL, cao độ địa hình và khoảng cách tới địa hình nếu UA cung cấp. Mission hiện không cho nhập `Wgs84Ellipsoid` trực tiếp để tránh biến sai số GNSS/geoid thành cao độ bay.

Simulator tạm quy đổi `MeanSeaLevel` sang độ cao tương đối bằng cách trừ độ cao ellipsoid của Home Dock. Đây là phép gần đúng; khi có ICD của UA hoặc dịch vụ geoid/terrain thật phải thay bằng phép chuyển đổi datum chính xác. GeoJSON position có phần tử thứ ba luôn được hiểu là độ cao ellipsoid theo RFC 7946, không dùng để nhét AGL/MSL khi chưa chuyển đổi.

Mission Planner không bắt đầu chuyến bay. Người lập tuyến lưu draft rồi chọn `Set tuyến cố định`; mỗi UAV chỉ có một tuyến `Active`, tuyến active trước đó tự chuyển thành `Inactive`.

Nút `Start Mission` nằm trong Device Operations của UAV. Simulator lấy tuyến `Active`, bay lần lượt qua waypoint rồi tự quay về Home Dock. `TAKEOFF` độc lập vẫn được giữ cho mục đích kiểm thử hoặc vận hành thủ công sau này.

## Điểm thay thế khi có tài liệu UA

`IUaGateway` là ranh giới tích hợp. Khi nhận API/SDK/ICD thật, thay `SimulatedUaGateway` bằng adapter UA nhưng giữ nguyên domain/API của Device Operations nếu có thể.
