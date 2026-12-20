# Cleanup log

**English** · [Tiếng Việt](#tiếng-việt)

Why files and old working notes were removed, so the same mistakes are not made again.

## 2026-12-20

### Files removed
| Item | Reason |
|---|---|
| Shared folder copy of `addin/`, `build.sh`, `web/addin/*.zip`, `README.md`, `.gitignore`, `docs/` | Copy of the old layout from before the move to `src/`, `releases/`, `tools/`. The repo is the only source now. |
| `RevitBackSave_2026.zip`, `RevitBackSave_2027.zip` (shared folder) | Builds under the old name BackSave. Replaced by `releases/RevitBackVer_<year>.zip` and the `BackVer_1.0.0` release. |
| `docs/readme/report-card.jpg`, `docs/readme/report-overview.jpg` | Merged into one balanced picture, `docs/readme/report-preview.jpg`. |
| `src/PdfWriter.cs` (earlier) | Wrote each PDF page as one 150 dpi image, which looked blurry. Replaced by `src/PdfDoc.cs` (real text, embedded font). |
| Work folder on the user's PC: `test\run1` … `test\run11` (~589 MB, moved to the Recycle Bin) | Output of earlier test runs; `run12` is the newest and the only one kept. |
| Work folder: old zips (`BackSave_full.zip`, `RevitBackSave_2026/2027.zip`), old extracted `revit-backsave` folder, loose `index.html`/`README.md`, loose run3 files in `test\` (~54 MB, Recycle Bin) | Superseded by `BackVer_1.0.0.zip` and `run12`. `test\_backup_20261220` kept on purpose (user's choice). |
| `ReportPdf`: `StatusOrder`, `Xyz`, `MaxLostCards`, `Painter.Text`, `Painter.Finish` | Left over from the one-card-per-element report; nothing calls them since the grouped report. |

### Old ideas dropped, and the lesson
| Dropped | Why | Lesson |
|---|---|---|
| Name "BackSave" | Chosen without asking; the project is called BackVer. | Ask before naming anything the user will see. |
| One PDF card and one picture per element | 85 pages for a small model; unusable on big projects. | Group by family type and reason; pictures only for real losses; full list in Excel. |
| PDF pages as images | Blurry when zoomed, text not searchable. | Write real PDF text. |
| Ghost colour set per category | An element override cannot undo a category's halftone or transparency, so the red subject looked pale. | Set the grey ghost per element. |
| Surface transparency 0 / hidden line for glass | Glass kept its material transparency. | Make the subject's material opaque inside the rolled-back picture transaction. |
| Re-assigning the crop box transform | Revit rejects it for perspective views, and JSON rounding breaks orthonormal axes. | Rebuild exact axes; change only Min/Max on the view's own box. |
| Snowdon Towers sample for tests | Froze Revit 2027 (Steel Connections / LocalDB) and was too heavy. | Test with `DynamoSampleModel.rvt` (6.4 MB). |
| Picking the shortest plan name for level overviews | Picked "Site": small and rotated. | Prefer the plan named like the level; avoid site plans. |
| Pictures of sun path, work plane grid, render views | Nothing can be shown in red. | Card says "(no picture)". |

---

## Tiếng Việt

Ghi lại lý do bỏ file và các ghi chú cũ, để không lặp lại lỗi cũ.

**File đã bỏ:** các thư mục test `run1` đến `run11` trên máy (~589 MB, đã vào Thùng rác, chỉ giữ `run12`), các zip cũ, thư mục `revit-backsave` cũ và file lẻ của run3 (~54 MB; giữ `test\_backup_20261220` theo lựa chọn của bạn), bản sao bố cục cũ trong thư mục dùng chung (`addin/`, `build.sh`, `web/addin`), các zip mang tên cũ BackSave, 2 ảnh README đã ghép thành `report-preview.jpg`, `PdfWriter.cs` (PDF dạng ảnh bị mờ), và các hàm không còn dùng trong `ReportPdf` từ thời mỗi đối tượng một thẻ.

**Ý tưởng cũ đã bỏ và bài học:**
- Tên "BackSave" tự đặt, không hỏi trước. Bài học: hỏi trước khi đặt tên.
- Mỗi đối tượng một thẻ và một ảnh: 85 trang, không dùng được cho công trình lớn. Bài học: gom nhóm theo family type và lý do, chỉ mục mất thật mới có ảnh, danh sách đầy đủ để trong Excel.
- PDF dạng ảnh bị mờ. Bài học: dùng chữ thật.
- Làm mờ theo category khiến đối tượng chính bị nhạt. Bài học: làm mờ theo từng đối tượng.
- Kính vẫn trong suốt dù đã override. Bài học: cho vật liệu đục trong lúc chụp rồi hoàn tác.
- Gán lại hệ trục crop box bị Revit từ chối. Bài học: dựng lại trục chuẩn và chỉ đổi Min/Max.
- File mẫu Snowdon Towers làm treo Revit 2027. Bài học: test bằng DynamoSampleModel.rvt.
- Mặt bằng tổng quan chọn nhầm view "Site". Bài học: ưu tiên view trùng tên tầng.
- Ảnh sun path, work plane grid, view render không tô đỏ được. Bài học: ghi "(no picture)".
