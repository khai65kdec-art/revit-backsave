# BackVer

Open a newer Revit model in an older Revit. / Mở file Revit bản mới bằng Revit bản cũ.

<a href="https://github.com/khai65kdec-art/revit-backver/archive/refs/heads/download.zip"><img src="docs/download.png" alt="Download BackVer" width="340"></a>

**Version 1.0.0** · [Details / Chi tiết](docs/DETAILS.md) · [Changelog](docs/CHANGELOG.md) · [Releases](../../releases)

<img src="docs/readme/report-preview.jpg" width="820" alt="Report: summary page and overview plan (red = not transferred, orange = kept as a shape)">

## English

### Install
1. Click **Download**, right-click the zip > **Extract All**.
2. Close Revit, double-click **Install-BackVer**. No admin rights needed.
3. Start Revit and choose **Always Load** if it asks.

Needs Windows 10/11 and Revit 2022–2027, both the newer and the older version. The file is not signed, so Windows may ask first: **More info** > **Run anyway**. On a company PC, IT may block it.

### Use
1. **Newer Revit:** open the model, tab **BackVer** > **1. Export**, save the `.rbk` file.
2. **Older Revit:** make a new project from your template, tab **BackVer** > **2. Rebuild**, choose the `.rbk` file, then **Save As**.
3. Read the **PDF and Excel report** next to the new file. It lists what was not kept.

### Good to know
- Your original model is never changed, and nothing is uploaded.
- Stairs, railings, roofs, curtain walls and missing families come back as **shapes**: same look and parameters, but not editable as families.
- **Not kept:** dimensions, keynotes, legends, links, groups. [Full list](docs/DETAILS.md#known-limits)
- **Check your walls:** in 1.0.0, walls with an edited profile, cut or attached to a roof can come back as plain rectangles, and the report does not say so.
- Tested from Revit 2027 to 2026. Other versions are not tested yet.

---

## Tiếng Việt

### Cài đặt
1. Bấm **Download**, chuột phải vào file zip > **Extract All**.
2. Tắt Revit, bấm đúp **Install-BackVer**, không cần quyền admin.
3. Mở Revit, nếu được hỏi thì chọn **Always Load**.

Cần Windows 10/11 và Revit 2022–2027, có cả bản mới lẫn bản cũ. File chưa ký số nên Windows có thể hỏi: bấm **More info** > **Run anyway**. Máy công ty có thể bị IT chặn.

### Cách dùng
1. **Revit bản mới:** mở model, tab **BackVer** > **1. Export**, lưu file `.rbk`.
2. **Revit bản cũ:** tạo project mới từ template của bạn, tab **BackVer** > **2. Rebuild**, chọn file `.rbk`, rồi **Save As**.
3. Đọc **báo cáo PDF và Excel** nằm cạnh file mới, trong đó liệt kê những gì không giữ được.

### Cần biết
- Model gốc không bị thay đổi, không có gì được tải lên mạng.
- Cầu thang, lan can, mái, vách kính và family bị thiếu trở lại dưới dạng **hình khối**: giống hình, đủ thông số, nhưng không sửa như family được.
- **Không giữ được:** dim, keynote, legend, link, group. [Danh sách đầy đủ](docs/DETAILS.md#tiếng-việt)
- **Nhớ kiểm tra tường:** ở bản 1.0.0, tường đã sửa profile, bị cắt hoặc attach vào mái có thể trở lại thành hình chữ nhật thường mà báo cáo không ghi.
- Đã test từ Revit 2027 xuống 2026. Các phiên bản khác chưa test.

---

## Problems / Gặp lỗi
[Open an issue](../../issues/new/choose) and attach the `*_report.json` file. / [Tạo issue](../../issues/new/choose) và đính kèm file `*_report.json`.

## Support / Ủng hộ
If this tool saves you time, you can support the author by bank transfer:

Nếu công cụ này giúp ích cho bạn, bạn có thể ủng hộ tác giả qua chuyển khoản:

- **Bank Name:** Military Commercial Joint Stock Bank (MB Bank)
- **Account Holder:** NGUYEN SY KHAI
- **Account Number:** 999262002
- **SWIFT Code:** MSCBVNVX
- **Receiving Currency:** VND

Note: If sending via Wise, please select VND as the receiving currency.

Lưu ý: Nếu chuyển qua Wise, hãy chọn VND làm loại tiền nhận.

<img src="docs/donate-vietqr.png" alt="VietQR NGUYEN SY KHAI 999262002" width="200">

## License
[MIT](LICENSE) © 2026 Nguyen Sy Khai. Not affiliated with Autodesk. Revit is a trademark of Autodesk, Inc.
