# Tổng quan IOC và tài liệu dự án

Cập nhật ngày **27/11/2026**, theo mã nguồn hiện tại của `ioc-system`.

## Tài liệu dùng để triển khai

**[Đặc tả hệ thống IOC](ioc-system/docs/dac-ta-he-thong.md)** là tài liệu mô tả hiện trạng: nghiệp vụ, màn hình, trạng thái, phân quyền, API, dữ liệu, kiểm tra khả năng bay, media, audit và các phần chưa có. File này thay nội dung định hướng cũ của `IOC-system-overview.md`; không duy trì hai bộ quy tắc nghiệp vụ song song.

[README dự án](ioc-system/README.md) hướng dẫn môi trường Windows, cấu hình, chạy backend/frontend/Docker, đồng bộ dữ liệu, media, log và kiểm thử. [AGENTS.md](ioc-system/AGENTS.md) là hướng dẫn làm việc với mã nguồn, không phải đặc tả sản phẩm.

## Hệ thống hiện tại

IOC điều phối ở mức mission và giám sát, không trực tiếp giữ thăng bằng hoặc điều khiển động cơ UAV. Hệ thống gồm API .NET 10, React/TypeScript, PostgreSQL/PostGIS, SignalR, MediaMTX và Seq.

- Điều hành thiết bị, GIS 2D/3D, tuyến mẫu và snapshot chuyến bay đã có. Mỗi UAV gắn một Home Dock, bắt đầu mission tại Dock và tự quay về sau khi hoàn thành tuyến.
- Simulator hỗ trợ HOLD/RESUME, chỉnh waypoint/thời gian quan sát trong chuyến bay, RTH có kiểm tra tuyến về và LAND tìm điểm đáp phù hợp trên dữ liệu bản đồ.
- Công trình lưu bền trong PostGIS, đồng bộ theo tile mỗi 24 giờ; terrain dùng Cesium. Cao độ vận hành dùng chung WGS84 ellipsoid.
- Có 5 nhóm quyền mặc định và các permission theo thao tác; Admin chỉ khởi tạo qua bootstrap hệ thống.
- Giám sát tổng là lưới nguồn video riêng; kho video phục vụ truy xuất bản ghi camera/UAV, không có upload tùy ý.

Các thao tác bay/telemetry đang do `SimulatedUaGateway` cung cấp. Camera demo phát lặp file qua MediaMTX. Không coi các trạng thái hoặc API của IOC hiện tại là hợp đồng do UA đã chấp thuận.

## Ranh giới tích hợp UA

Chưa chốt UA cung cấp SDK, HTTP API, MAVLink hay một cơ chế khác. Cần xác nhận transport/port, chứng thực, lệnh/ACK/event, telemetry, cao độ, failsafe, video, đồng bộ thời gian và quyền IOC–MQ20. Chưa có adapter UA thật, scheduling, gimbal hoặc pipeline AI hoàn chỉnh. Danh sách việc còn thiếu và điều kiện kiểm chứng nằm trong đặc tả.

Khi có thiết bị thật, phải thay bước khôi phục trạng thái simulator sau restart bằng đối soát UA và xác nhận thiết bị đã áp dụng lệnh/tuyến. HTTP 202 hoặc việc IOC đã lưu DB không chứng minh UAV đã thực hiện.

## Tài liệu yêu cầu đầu vào

| Tài liệu | Vai trò |
|---|---|
| [Hệ thống phần mềm và màn hình trung tâm](<hệ thống phần mềm và màn hình hiển thị ở trung tâm.docx>) | Yêu cầu tổng thể các phân hệ và màn hình trung tâm |
| [Kịch bản demo UA](Kich_ban_Demo_UAV_United_Aircraft-v2.docx) | Bối cảnh, cấu hình và các tình huống trình diễn thiết bị |
| [Kế hoạch kiểm thử demo](Ke_hoach_kiem_thu_demo_UAV_UA_Geleximco.docx) | Mục tiêu, tổ chức và các bài kiểm chứng tại UA |

Đây là đầu vào để đối chiếu phạm vi, không phải danh sách tính năng đã hoàn thành. Mỗi thay đổi nghiệp vụ tiếp theo cập nhật đặc tả cùng code và test; README giữ vai trò hướng dẫn vận hành.
