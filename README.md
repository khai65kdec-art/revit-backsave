<p align="center"><img src="docs/logo.png" width="72" alt="BackVer"></p>

# BackVer – Downgrade Revit files

**English** · [Tiếng Việt](#tiếng-việt)

Open a Revit 2027 model in Revit 2026 (or any older version down to 2022). BackVer rebuilds the model in the older Revit, keeps as much as possible, and gives you a short PDF and an Excel list of everything that could not be kept.

<p align="center"><img src="docs/readme/report-preview.jpg" width="820" alt="Report: summary page and overview plan (red = not transferred, orange = kept as a shape)"></p>

**[⬇ Download the latest release](https://github.com/khai65kdec-art/revit-backver/releases/latest)** · Windows · Revit 2022–2027 · free, MIT licence

### Quickstart
1. Download `BackVer_<version>.zip` from [Releases](https://github.com/khai65kdec-art/revit-backver/releases/latest), unzip it, close Revit and double-click **`Install.cmd`**. It installs the add-in into every Revit 2022–2027 on the PC.
2. Open the model in the **newer** Revit → **BackVer** tab → **Downgrade** → choose the older version.

That is all. BackVer exports the model, starts the older Revit, finds the families, rebuilds, and leaves the result open there. `<model>_R<version>.rvt` and the report (`*_report.pdf`, `*_report.xlsx`) are saved next to the original, or in `Documents\BackVer` for cloud and unsaved models. Existing files are never overwritten. The new project uses the default template of the older Revit. Families are searched in the library folders set in the older Revit (Options → File Locations → Places) and in Autodesk's library.

**Manual steps**, for example when the two Revit versions are on different computers: **Manual steps → 1. Export** in the newer Revit saves a `.rbk` package. In the older Revit, create a project from your template, then **Manual steps → 2. Rebuild** and Save As.

> **The add-in is not code-signed.** Windows SmartScreen may warn about `Install.cmd`: click *More info* → *Run anyway*. Revit asks once about an unsigned add-in: click **Always Load**. If Revit says the DLL cannot be loaded, right-click the downloaded zip → *Properties* → tick *Unblock*, then unzip again.

**Supported:** Windows 10/11 · Revit 2022, 2023, 2024 (.NET Framework 4.8), 2025, 2026 (.NET 8), 2027 (.NET 10). Install the add-in in both the newer and the older Revit.

**Try it in one minute:** use a sample model that ships with Revit, for example `C:\ProgramData\Autodesk\RVT 2027\Dynamo\Samples\Data\DynamoSampleModel.rvt` (6.4 MB). Sample models belong to Autodesk and are not included here.

### How it works
```
newer Revit                 .rbk package (zip)                 older Revit
Export     ───────────────►  model.json  (elements, types,  ──► Rebuild
   reads everything           views, sheets, parameters)        native element when possible,
   with the Revit API         geom/*.bin  (meshes)                otherwise a shape with the same
   + takes pictures           images/*.png (report pictures)     geometry, category and parameters
                                                                 ──► *_report.pdf  *_report.xlsx  *_report.json
```
The .rvt format is closed. BackVer does not edit it: it runs inside Revit through the public Revit API, so the model never leaves your computer. The source model is never changed: pictures are taken in a temporary view and everything is rolled back. `web/index.html` is an optional offline page (nothing is uploaded) to check which Revit version saved a file, inspect a package and filter a report.

### Verify a downgraded copy
Works for a copy made by BackVer **or by any other tool**. In the newer Revit, open the original, click **BackVer → Verify a copy** and choose the downgraded `.rvt`. BackVer opens the copy in the background, compares it with the original and saves `<copy>_verify.pdf` and `<copy>_verify.xlsx` next to it:
- **Missing:** elements, views and 2D items that are not in the copy.
- **Changed:** a different type, volume, surface area or position.
- **Now a shape:** elements that look the same but can no longer be edited as a family or system element.
- **Data:** every parameter value that differs.

Elements are matched by UniqueId, then by type and place. Nothing is uploaded and neither file is changed.

### What is kept
- **Native elements:** levels, grids, basic walls (type, layers, heights, constraints, location line), floors, ceilings, rooms, and family instances (doors, windows, furniture, columns, beams...) when the family exists in the template or the family library.
- **Shapes (DirectShape):** roofs, stairs, railings, curtain panels and mullions, in-place families, MEP and any other modelled element, plus families missing from the older version. Same geometry, materials and category, with all parameters (built-in ones prefixed `BS_`). Doors and windows kept as shapes still cut their wall.
- **Parameters:** project and shared parameters are recreated and filled, shared parameter GUIDs are kept. Project information.
- **Views:** floor/ceiling/structural plans, sections, elevations, section callouts, drafting views, 3D and **camera (perspective) views** with eye position, direction, section box and crop region, view range, scale, detail level, visual style, hidden categories, view template (by name), view properties and render settings.
- **Sun and location:** sun settings of each view, latitude/longitude, time zone and true north (project position), so sun paths and shadows match.
- **Drawings:** text notes, detail lines (with line styles), filled regions, tags, room tags and detail components; sheets (number, name, title block, viewport positions); schedules (fields).
- **Worksets:** by name, if the new project is workshared before rebuilding.

### Known limits
- **Not rebuilt:** dimensions, spot elevations, keynotes, revision clouds, legends, area plans, walkthroughs, links, groups (members are kept, ungrouped), sun path graphics, raster images. Each is listed in the report.
- **Kept as shapes, not families:** stairs, railings, roofs, curtain panels and mullions, in-place families, and families missing from the older version's library. They look the same and keep their parameters, but cannot be edited as families.
- **Size and time:** shapes are heavier than families, so the rebuilt file is larger (6.4 MB → 39 MB in testing). The test model took under 1 minute to export and under 1 minute to rebuild. Large projects take longer; pictures for the report stop after 10 minutes.
- About 5 % of parameter values and special schedules (key schedules, note blocks) are not reproduced.
- Structural models with Steel Connections can freeze Revit 2027 on open if SQL Server Express LocalDB is broken (a Revit installation issue).

**Found a problem?** [Open an issue](https://github.com/khai65kdec-art/revit-backver/issues/new/choose) and attach the `*_report.json` file.

### Tested
2026-12-20, Revit 2027 → 2026, DynamoSampleModel (6.4 MB): 81 native, 227 shapes, 8 skipped, 7 failed (6 tags of property lines, 1 missing detail family); all 19 views rebuilt with crop regions, incl. 5 camera views, sun settings and site location; source file unchanged (same SHA256); PDF report 85 pages.

### Unattended mode
Create `%LOCALAPPDATA%\RevitBackVer\auto_<version>.json`, then start that Revit:
- Export: `{"Mode":"export","Input":"D:\\a.rvt","Output":"D:\\a.rbk","Images":300}`
- Rebuild: `{"Mode":"import","Input":"D:\\a.rbk","Output":"D:\\a_2026.rvt","FamilyLibrary":"C:\\ProgramData\\Autodesk\\RVT 2026\\Libraries\\English"}`
- One click: `{"Mode":"downgrade","Input":"D:\\a.rvt","Target":"2024"}` (same as the ribbon button)

Progress goes to `auto_status.txt` in the same folder.

### Changes
See [CHANGELOG.md](CHANGELOG.md).

### Build
Needs .NET SDK 8 and 10: `tools/build.sh` (or `tools/build.sh 2023 2025`). Source in `src/`, zips go to `releases/`.

### Folder layout
```
Install.cmd      one-click install
releases/        add-in zips, one per Revit version
web/index.html   offline web tool
src/             add-in source (C#)
tools/           build and install scripts
docs/            images
Local/           your own test files and reports (ignored by git)
```

### Licence
MIT, see [LICENSE](LICENSE). BackVer is written from scratch on the public Revit API. It contains no code, engine or files from revitdowngrade.com, rvtconvert.com or any other converter, and it is not affiliated with Autodesk. Revit is a trademark of Autodesk, Inc.

### Support this project
If BackVer saves you time, you can buy me a coffee:

<img src="docs/donate-vietqr.png" width="200" alt="VietQR">

| | |
|---|---|
| Bank | Military Commercial Joint Stock Bank (MB Bank) |
| Account holder | NGUYEN SY KHAI |
| Account number | 999262002 |
| SWIFT code | MSCBVNVX |
| Receiving currency | VND |

If sending via Wise, please select VND as the receiving currency.

---

## Tiếng Việt

Mở model Revit 2027 bằng Revit 2026 (hoặc bản cũ hơn, thấp nhất 2022). BackVer dựng lại model trong Revit bản cũ, giữ tối đa nội dung, và xuất một báo cáo PDF ngắn cùng file Excel liệt kê mọi thứ không giữ được.

**[⬇ Tải bản mới nhất](https://github.com/khai65kdec-art/revit-backver/releases/latest)** · Windows · Revit 2022–2027 · miễn phí, giấy phép MIT

**Bắt đầu nhanh**
1. Tải `BackVer_<version>.zip` ở mục [Releases](https://github.com/khai65kdec-art/revit-backver/releases/latest), giải nén, tắt Revit rồi bấm đúp **`Install.cmd`**. Add-in được cài cho mọi bản Revit 2022–2027 trên máy.
2. Mở model trong Revit bản **mới** → tab **BackVer** → **Downgrade** → chọn bản cũ.

Chỉ vậy thôi. BackVer tự export, tự mở Revit bản cũ, tự tìm family, dựng lại và để model mở sẵn ở đó. File `<model>_R<version>.rvt` và báo cáo `*_report.pdf`, `*_report.xlsx` nằm cạnh file gốc, hoặc trong `Documents\BackVer` nếu model ở trên cloud hay chưa lưu. Không bao giờ ghi đè file có sẵn. Project mới dùng template mặc định của Revit bản cũ. Family được tìm trong các thư mục thư viện đã đặt ở Revit bản cũ (Options → File Locations → Places) và thư viện của Autodesk.

**Làm từng bước (Manual steps)**, ví dụ khi hai bản Revit ở hai máy khác nhau: ở Revit mới bấm **Manual steps → 1. Export** để lưu gói `.rbk`. Ở Revit cũ tạo project từ template của bạn, bấm **Manual steps → 2. Rebuild** rồi Save As.

> **Add-in chưa được ký số.** Windows SmartScreen có thể cảnh báo `Install.cmd`: bấm *More info* → *Run anyway*. Revit hỏi một lần về add-in chưa ký: bấm **Always Load**. Nếu Revit báo không nạp được DLL: chuột phải file zip đã tải → *Properties* → tích *Unblock*, rồi giải nén lại.

**Thử trong một phút:** dùng model mẫu có sẵn khi cài Revit, ví dụ `C:\ProgramData\Autodesk\RVT 2027\Dynamo\Samples\Data\DynamoSampleModel.rvt` (6.4 MB). Model mẫu thuộc về Autodesk nên không đính kèm ở đây.

**Kiểm chứng bản đã hạ (Verify):** dùng được cho bản hạ bằng BackVer hoặc bất kỳ công cụ nào khác. Ở Revit bản mới, mở file gốc, bấm **BackVer → Verify a copy** rồi chọn file `.rvt` đã hạ. BackVer so hai file và lưu `<copy>_verify.pdf`, `<copy>_verify.xlsx` cạnh file đó: phần bị thiếu, phần đổi loại, thể tích hoặc vị trí, phần chỉ còn hình khối, và mọi thông số khác nhau. Không tải gì lên mạng, không sửa file nào.

**Giữ được:** level, grid, tường, sàn, trần, phòng, family (nếu có ở bản cũ) dạng gốc; các đối tượng còn lại giữ hình dạng, vật liệu và toàn bộ thông số; shared parameter (giữ GUID); mặt bằng, mặt cắt, mặt đứng, callout, drafting view, view 3D và camera render (vị trí mắt, phối cảnh, section box, crop), view range, tỷ lệ, kiểu hiển thị, ẩn/hiện category, view template, cài đặt render; sun settings, tọa độ địa lý, hướng bắc thực; text, detail line, filled region, tag, room tag, detail component; sheet, schedule; workset.

**Chưa giữ được:** kích thước (dim), cao độ điểm, keynote, revision cloud, legend, link, nhóm, ký hiệu sun path, ảnh raster; khoảng 5 % giá trị thông số. Cầu thang, lan can, mái, panel kính và family thiếu ở bản cũ được giữ dạng hình khối (giống hình, đủ thông số, nhưng không sửa như family được). File dựng lại nặng hơn (6.4 MB → 39 MB khi test). Tất cả đều có trong báo cáo.

**Gặp lỗi?** [Tạo issue](https://github.com/khai65kdec-art/revit-backver/issues/new/choose) và đính kèm file `*_report.json`.

**Bản quyền:** MIT. BackVer được viết mới hoàn toàn trên Revit API công khai, không dùng mã nguồn, lõi chuyển đổi hay file nào của revitdowngrade.com, rvtconvert.com hay công cụ khác, và không liên quan tới Autodesk.

**Ủng hộ dự án:** quét mã VietQR ở trên, hoặc chuyển khoản MB Bank, chủ tài khoản NGUYEN SY KHAI, số tài khoản 999262002 (SWIFT MSCBVNVX, nhận VND; gửi qua Wise thì chọn VND).
