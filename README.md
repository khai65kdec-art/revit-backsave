<img src="docs/logo.png" width="96" align="right" alt="BackSave">

# BackSave – Hạ version file Revit (2027/2026/2025/2024/2023 → bản cũ hơn, tối thiểu 2022)

Gồm 2 phần:

| Phần | Chạy ở đâu | Làm gì |
|---|---|---|
| `web/index.html` | Trình duyệt, chạy offline, không upload file | Kiểm tra file .rvt lưu ở bản nào, hướng dẫn từng bước, xem gói .rbk, xem báo cáo + xuất CSV |
| Add-in `RevitBackSave` | Trong Revit (bản mới và bản cũ) | Nút **1. Xuất gói** (bản mới) và **2. Dựng lại** (bản cũ) |

## Vì sao cần add-in
File .rvt là định dạng đóng của Autodesk. Revit không cho Save As về bản cũ, và không trang web nào tự viết được file .rvt bản cũ
(revitdowngrade.com và rvtconvert.com đều chạy bộ chuyển đổi mã đóng trên server). Chỉ Revit mới ghi được file .rvt hợp lệ,
nên BackSave dùng chính Revit API: đọc hết dữ liệu ở bản mới, rồi dựng lại trong bản cũ.

## Cách dùng
1. Giải nén `RevitBackSave_<version>.zip` vào `%AppData%\Autodesk\Revit\Addins\<version>\` cho **cả bản mới và bản cũ**.
2. Revit bản mới: mở file → tab **BackSave** → **1. Xuất gói** → lưu `.rbk`.
3. Revit bản cũ: File → New → Project từ template công ty (bật Worksharing trước nếu cần giữ workset) → **2. Dựng lại** → chọn `.rbk`
   và (khuyên dùng) thư mục thư viện family của bản cũ.
4. Save As `.rvt`. Cạnh file `.rbk` sẽ có:
   - `*_report.pdf`: báo cáo có **ảnh minh họa, vị trí (level, view, tọa độ mm), category, family/type và lý do** cho từng đối tượng không giữ được dạng gốc và từng mục không chuyển được (2D, link, view chưa hỗ trợ...).
   - `*_report.json`: cùng dữ liệu, mở bằng `web/index.html` (tab 4) để lọc, tìm và xuất CSV.

Ảnh được chụp ở bước 1 (Revit bản mới) trong một view 3D tạm, đối tượng tô đỏ, có section box quanh nó; mô hình gốc không bị thay đổi (mọi thay đổi tạm được hoàn tác). Tối đa 300 ảnh, khoảng 10 phút.

## Dữ liệu được giữ
- **Dựng lại dạng gốc (native):** Level, Grid, tường Basic (type + lớp vật liệu + chiều cao/ràng buộc/offset/location line), sàn, trần,
  phòng (tên, số), family instance (cửa, cửa sổ, nội thất, cột, dầm...) khi family có trong template hoặc thư mục thư viện.
- **Giữ dạng hình khối (DirectShape):** mái, cầu thang, lan can, vách kính, family in-place, MEP và mọi đối tượng có hình còn lại,
  cùng các family không có ở bản cũ. Giữ hình dạng, vật liệu, category, toàn bộ thông số (thông số built-in thêm tiền tố `BS_`).
  Cửa/cửa sổ dạng hình khối vẫn được khoét lỗ trên tường.
- **Thông số:** project/shared parameter được tự tạo và gán lại, giữ GUID shared parameter. Thông tin dự án (Project Information).
- **View, sheet, schedule:** mặt bằng, mặt bằng trần, 3D; sheet (số, tên, title block, vị trí viewport); schedule (đúng các cột).
- **Không chuyển:** kích thước, tag, text, chi tiết 2D, nhóm (thành viên vẫn giữ, chỉ bỏ nhóm), file link. Tất cả được đếm trong báo cáo.

## Chạy tự động (không cần bấm)
Tạo `%LOCALAPPDATA%\RevitBackSave\auto_<version>.json` rồi mở Revit bản đó:
- Xuất: `{"Mode":"export","Input":"D:\\a.rvt","Output":"D:\\a.rbk","Images":300}`
- Dựng lại: `{"Mode":"import","Input":"D:\\a.rbk","Output":"D:\\a_2026.rvt","FamilyLibrary":"C:\\ProgramData\\Autodesk\\RVT 2026\\Libraries\\English"}`

Tiến trình ghi vào `auto_status.txt` cùng thư mục.

## Build lại add-in
Cần .NET SDK 8 và 10: `./build.sh` (hoặc `./build.sh 2023 2025`). Kết quả ở `dist/`.

## Đã kiểm tra thực tế
2026-12-20, trên máy có Revit 2027 và 2026: file mẫu DynamoSampleModel (6,4 MB) hạ 2027 → 2026 thành công.
59 đối tượng dựng lại dạng gốc, 227 giữ dạng hình khối kèm thông số, 8 vách kính giữ qua đố và tấm kính, 0 lỗi.

## Giới hạn đã biết
- Schedule loại đặc biệt (ví dụ "How do I", schedule ghi chú/key) không tạo lại được.
- Một phần nhỏ thông số không ghi được (61/1132 trong lần test), chủ yếu do kiểu dữ liệu khác giữa hai bản.
- View mặt đứng, mặt cắt, chi tiết, render và đối tượng 2D (dim, tag, text, detail) chưa chuyển.
- Family không có trong thư viện của bản cũ sẽ thành hình khối, nên file kết quả nặng hơn file gốc (6,4 MB → 39 MB trong lần test).
- File kết cấu có Steel Connections có thể làm Revit 2027 treo khi mở nếu SQL Server Express LocalDB hỏng (lỗi cài đặt Revit, không phải add-in).
