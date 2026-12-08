# PLAN-process-monitor-report

> SPEC: `.ai/specs/SPEC-process-monitor-report.md`
> Date: 2026-12-08

---

## 1. Files thay đổi

| File | Action | Ghi chú |
|------|--------|---------|
| `process-monitor/requirements.txt` | Create | Chỉ 1 dependency: `psutil` (cross-platform, thay cho `pgrep`/`ps`) |
| `process-monitor/monitor.py` | Create | Entry point CLI (argparse), vòng lặp chính, xử lý Ctrl+C |
| `process-monitor/src/__init__.py` | Create | Empty, đánh dấu package |
| `process-monitor/src/targets.py` | Create | Parse `--target label=...;pid=...|pattern=...`, validate (duplicate label, thiếu pid/pattern) |
| `process-monitor/src/process_tree.py` | Create | Resolve root process (theo PID hoặc tên), discover/refresh process con qua `psutil` |
| `process-monitor/src/sampler.py` | Create | Vòng lặp lấy mẫu RAM/CPU định kỳ, lưu time-series trong bộ nhớ, bắt `psutil.NoSuchProcess` |
| `process-monitor/src/svg_chart.py` | Create | Vẽ line chart dạng SVG thuần (không phụ thuộc thư viện ngoài/CDN) cho nhiều series trên 1 biểu đồ |
| `process-monitor/src/report.py` | Create | Build 3 loại HTML: per-app report, comparison report |
| `process-monitor/.gitignore` | Create | Ignore `output/`, `__pycache__/` |
| `process-monitor/README.md` | Create | Hướng dẫn cài đặt + chạy + ví dụ CLI |

> Thư mục `process-monitor/` hoàn toàn mới, độc lập, nằm cạnh `stress-test/`, `dotnet-host/`, `node-sidecar/`, `socketionet/` ở root repo. Không sửa bất kỳ file nào ngoài thư mục này (đúng BR-7/SPEC §8).

---

## 2. Steps (theo thứ tự dependency)

**[MON-01]** Create `src/targets.py`
- Dataclass `Target(label: str, pid: int | None, pattern: str | None)`
- Hàm `parse_target(raw: str) -> Target`: parse chuỗi `key=value;key=value` (field `label` bắt buộc, và đúng 1 trong 2 field `pid`/`pattern` bắt buộc).
- Hàm `parse_targets(raw_list: list[str]) -> list[Target]`: gọi `parse_target` cho từng phần tử, raise `ValueError` rõ ràng nếu trùng `label` (BR validate, edge case "2 app cùng label").

**[MON-02]** Create `src/process_tree.py`
- Hàm `resolve_root(target: Target) -> psutil.Process | None`:
  - Nếu có `pid`: `psutil.Process(pid)`, bắt `psutil.NoSuchProcess` → log cảnh báo, return `None` (BR-5/AC-6).
  - Nếu có `pattern`: duyệt `psutil.process_iter(['pid','name'])`, so khớp case-insensitive substring trên `proc.name()` (bỏ hậu tố `.exe` trước khi so sánh để nhất quán Windows/macOS/Linux) → lấy process đầu tiên khớp; không thấy → log cảnh báo, return `None`.
- Hàm `discover_children(root: psutil.Process) -> list[psutil.Process]`:
  - Dùng `root.children(recursive=True)`, bắt `psutil.NoSuchProcess`/`psutil.AccessDenied` cho từng con, bỏ qua con lỗi, không raise.
  - Gọi hàm này lại ở mỗi tick lấy mẫu để tự phát hiện con mới sinh ra (edge case "process con mới phát sinh").

**[MON-03]** Create `src/sampler.py`
- Dataclass `ProcessSeries(pid: int, name: str, role: Literal["root","child"], samples: list[tuple[float, float, float]], exited_at: float | None)` — mỗi sample là `(timestamp, rss_mb, cpu_percent)`.
- Class `Sampler`:
  - `__init__(self, targets: list[Target], interval_s: float)`: với mỗi target, resolve root (MON-02); nếu root `None` thì ghi nhận target "không tìm thấy" nhưng vẫn giữ các target khác (BR-5).
  - `run(self)`: vòng lặp `while not self._stopped`: với mỗi target hợp lệ → `discover_children` → với mỗi process (root + con, theo PID là key duy nhất trong dict `self.data[label]`): gọi `proc.cpu_percent(interval=None)` (non-blocking, dùng cách gọi "warm-up" lần đầu theo đúng pattern của `psutil` để tránh giá trị 0% sai lệch) + `proc.memory_info().rss / (1024*1024)`; bắt `psutil.NoSuchProcess` → đánh dấu `exited_at = time.time()` cho đúng pid đó, không xoá dữ liệu cũ (BR-4).
  - `time.sleep(interval_s)` giữa các tick.
  - `stop(self)`: set cờ dừng (gọi từ signal handler ở `monitor.py`).
  - Toàn bộ thao tác bọc try/except ở mức từng process để 1 process lỗi không làm hỏng cả vòng lặp (BR-4).

**[MON-04]** Create `src/svg_chart.py`
- Hàm `render_line_chart(series: list[dict], width=760, height=260, y_label="") -> str`:
  - Input: mỗi phần tử dict gồm `{"name": str, "color": str, "points": list[tuple[float_ts, float_value]]}`.
  - Tự tính min/max trục X (thời gian, normalize về giây từ lúc bắt đầu) và trục Y (giá trị), vẽ polyline SVG cho từng series, trục + lưới + legend đơn giản bằng `<text>`/`<line>` thuần SVG.
  - Không dùng thư viện vẽ biểu đồ ngoài (matplotlib/plotly) hay CDN JS — SVG string nhúng thẳng vào HTML, tự chứa (offline-friendly, đúng convention "không thêm dependency không cần thiết" của CLAUDE.md).

**[MON-05]** Create `src/report.py`
- Hàm `summarize(samples: list[tuple]) -> dict` → `{"peak_rss_mb", "avg_rss_mb", "min_rss_mb", "peak_cpu", "avg_cpu"}`; nếu `samples` rỗng → trả về dict với giá trị `None`/ghi chú "không đủ dữ liệu" (BR-6/AC-7).
- Hàm `render_app_report(label: str, process_series: dict[int, ProcessSeries]) -> str`:
  - HTML gồm: tiêu đề (label), 1 chart RAM theo thời gian (1 line/process, dùng `svg_chart`), 1 chart CPU% theo thời gian, bảng tóm tắt mỗi process (role, pid, name, peak/avg/min RAM, peak/avg CPU, trạng thái "exited at ..." nếu có).
- Hàm `render_comparison_report(all_targets: dict[str, dict[int, ProcessSeries]]) -> str`:
  - Với mỗi app: cộng dồn RAM/CPU của root+children tại từng timestamp gần nhau nhất (align theo tick index, vì tất cả app cùng chung 1 interval lấy mẫu) → 1 series tổng/app.
  - Vẽ 1 chart RAM tổng theo thời gian (1 line/app) + 1 chart CPU tổng theo thời gian (1 line/app) + bảng so sánh tóm tắt (peak/avg RAM, peak/avg CPU mỗi app, app nào thấp hơn).
- Hàm `write_reports(output_dir: str, run_id: str, data: dict[str, dict[int, ProcessSeries]]) -> list[str]`:
  - Tạo `output_dir` nếu chưa có, ghi file `report-<label>-<run_id>.html` cho từng app + `report-comparison-<run_id>.html`, trả về list đường dẫn đã ghi (để `monitor.py` in ra console).

**[MON-06]** Create `monitor.py` (entry point)
- `argparse`: `--target` (action `append`, bắt buộc ít nhất 1 lần), `--interval` (float, default `3.0`), `--output-dir` (default `process-monitor/output`).
- Parse targets qua `targets.parse_targets` (bắt `ValueError` → in lỗi rõ ràng, `sys.exit(1)` — edge case "trùng label").
- Khởi tạo `Sampler`, in log các target tìm được/không tìm được (AC-1, BR-5).
- Đăng ký `signal.signal(signal.SIGINT, handler)` → gọi `sampler.stop()`.
- Chạy `sampler.run()` trong vòng lặp chính (không cần thread riêng vì chương trình không làm gì khác trong lúc chạy — giữ đơn giản, không thêm phức tạp không cần thiết).
- Sau khi `run()` trả về (đã dừng): gọi `report.write_reports(...)`, in ra từng đường dẫn file đã tạo, `sys.exit(0)`.

**[MON-07]** Create `requirements.txt`, `.gitignore`, `README.md`
- `requirements.txt`: `psutil>=5.9`
- `.gitignore`: `output/`, `__pycache__/`, `*.pyc`
- `README.md`: hướng dẫn cài (`pip install -r requirements.txt`), ví dụ chạy cho đúng 2 app hiện có:
  ```
  python monitor.py --target "label=SampleApp;pattern=SampleApp" --target "label=SampleApp2;pattern=SampleApp2"
  ```
  và ví dụ dùng PID: `--target "label=SampleApp;pid=12345"`. Ghi rõ: Ctrl+C để dừng và xuất report; đường dẫn report in ra console sau khi dừng.

---

## 3. DI Registration

Không áp dụng — đây là Python script độc lập, không có DI container/CQRS/MediatR trong phạm vi này.

---

## 4. DB/API/Config changes

No DB/API changes.

**Config** (qua CLI args, không có file config/env riêng vì scope nhỏ — nếu sau này cần nhiều target cố định lặp lại, có thể bổ sung đọc từ file `.env`/JSON tương tự `stress-test/.env`, nhưng **ngoài phạm vi** PLAN này):
- `--target` (bắt buộc, lặp lại được)
- `--interval` = `3.0` (giây)
- `--output-dir` = `process-monitor/output`

---

## 5. Cursor Notes

- Đây là Python, không phải .NET — bỏ qua toàn bộ ghi chú .NET 6/Polly/EF ở template chung.
- Pattern tham chiếu: cấu trúc module hoá giống `stress-test/src/*.js` hiện có (mỗi file 1 trách nhiệm: config/parse, process discovery, sampling, report) — giữ cùng triết lý để dễ bảo trì song song 2 tool.
- Dependency: chỉ `psutil`. KHÔNG thêm `matplotlib`/`plotly`/`jinja2`/bất kỳ thư viện vẽ biểu đồ hay template engine nào khác — biểu đồ tự vẽ bằng SVG thuần trong `svg_chart.py`, HTML tự build bằng f-string, giữ đúng nguyên tắc "no unnecessary dependencies".
- KHÔNG sửa: bất kỳ file nào trong `dotnet-host/`, `node-sidecar/`, `socketionet/`, `stress-test/` — tool này chỉ đọc process info từ OS qua `psutil`.
- Cross-platform bắt buộc (BR-1): không dùng `subprocess` gọi `pgrep`/`ps`/`tasklist` trực tiếp — chỉ dùng API của `psutil`.
- Mỗi process (cha/con) phải lưu time-series riêng theo `pid`, không gộp số liệu khi ghi vào bộ nhớ (chỉ gộp lúc build report so sánh) — đúng BR-2.
- Toàn bộ thao tác đọc thông tin process phải bọc try/except theo từng process riêng lẻ (không để 1 process lỗi làm crash toàn bộ sampler) — đúng BR-4/BR-5/BR-6.
