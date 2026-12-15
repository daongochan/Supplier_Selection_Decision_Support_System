# Tài liệu Thuật toán MCDM: AHP, TOPSIS & Phân tích Độ nhạy

Tài liệu này trình bày chi tiết cơ sở toán học, quy trình tính toán, các giả định thiết kế và ví dụ số đối chiếu độc lập cho các thuật toán Hỗ trợ ra Quyết định Đa tiêu chí (MCDM - Multi-Criteria Decision Making) được triển khai trong hệ thống **Supplier Selection DSS**.

---

## 1. Phương pháp Phân tích Thứ bậc (AHP - Analytic Hierarchy Process)

Phương pháp AHP do Thomas L. Saaty đề xuất được sử dụng để xác định trọng số ưu tiên của các tiêu chí đánh giá nhà cung cấp thông qua ma trận so sánh cặp.

### 1.1. Thang đo Saaty 1–9

| Giá trị $a_{ij}$ | Ý nghĩa định tính |
| :---: | :--- |
| **1** | Hai tiêu chí có tầm quan trọng ngang nhau (Equal importance) |
| **3** | Tiêu chí $i$ quan trọng hơn nhẹ so với tiêu chí $j$ (Moderate importance) |
| **5** | Tiêu chí $i$ quan trọng hơn mạnh so với tiêu chí $j$ (Strong importance) |
| **7** | Tiêu chí $i$ quan trọng hơn rất mạnh so với tiêu chí $j$ (Very strong) |
| **9** | Tiêu chí $i$ quan trọng hơn tuyệt đối so với tiêu chí $j$ (Extreme importance) |
| **2, 4, 6, 8** | Các mức độ thỏa hiệp trung gian |
| **$1/a_{ji}$** | Giá trị nghịch đảo khi tiêu chí $j$ so sánh ngược lại với $i$ ($a_{ji} = 1 / a_{ij}$) |

### 1.2. Tính toán Trọng số: Phương pháp Trung bình Nhân theo hàng (RGMM)

Hệ thống triển khai phương pháp **Row Geometric Mean Method (RGMM)** (còn gọi là Logarithmic Least Squares Method). Đây là phương pháp chuẩn học thuật trong tài liệu AHP của Saaty, bảo toàn tính nghịch đảo ($w_i / w_j \approx a_{ij}$) và xấp xỉ chính xác eigenvector chính của ma trận:

1. **Tính trung bình nhân theo từng hàng:**
   $$r_i = \left( \prod_{j=1}^n a_{ij} \right)^{1/n} \quad \forall i = 1, \dots, n$$

2. **Chuẩn hóa vector trọng số (Tổng bằng 1.0):**
   $$w_i = \frac{r_i}{\sum_{k=1}^n r_k} \quad \forall i = 1, \dots, n$$

> **So sánh với Vector riêng chính xác (Principal Eigenvector):**
> - Với ma trận nhất quán hoàn toàn ($CR = 0$), kết quả RGMM trùng khớp tuyệt đối với Principal Eigenvector (sai số $0.0$).
> - Với ma trận thực tế không nhất quán nhưng chấp nhận được ($CR \le 0.10$), ví dụ ma trận chuẩn 4x4 của Saaty ($CR \approx 0.0433$), chênh lệch cực đại giữa RGMM và vector riêng chính xác (tính bằng `numpy.linalg.eig`) chỉ là **$0.001196$ ($\approx 1.2 \times 10^{-3}$)**.
> - Kết quả đối chiếu này được kiểm chứng độc lập và tự động hóa qua script `tools/verify/verify_mcdm.py`. Sai số cực nhỏ này hoàn toàn không làm thay đổi thứ tự ưu tiên của tiêu chí cũng như kết quả xếp hạng TOPSIS.

### 1.3. Kiểm tra Tính nhất quán (Consistency Check)

Để đảm bảo các phán đoán so sánh cặp của chuyên gia không bị mâu thuẫn logic:

1. **Tính tích $A \times w$:**
   $$(Aw)_i = \sum_{j=1}^n a_{ij} w_j$$

2. **Tính giá trị riêng cực đại $\lambda_{\max}$:**
   $$\lambda_{\max} = \frac{1}{n} \sum_{i=1}^n \frac{(Aw)_i}{w_i}$$

3. **Chỉ số nhất quán (Consistency Index - CI):**
   $$CI = \frac{\lambda_{\max} - n}{n - 1}$$
   *(Khi $n \le 2$, $CI = 0$ do luôn luôn nhất quán theo định nghĩa toán học).*

4. **Tỷ số nhất quán (Consistency Ratio - CR):**
   $$CR = \frac{CI}{RI}$$
   Trong đó, $RI$ (Random Index) là chỉ số ngẫu nhiên tra từ bảng Saaty:

| $n$ | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 |
| :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **RI** | 0.00 | 0.00 | 0.58 | 0.90 | 1.12 | 1.24 | 1.32 | 1.41 | 1.45 | 1.49 |

5. **Quy tắc chấp nhận:**
   - Nếu $CR \le 0.10$ ($10\%$): Ma trận đạt tính nhất quán. Trọng số $w$ đủ độ tin cậy để đưa vào TOPSIS.
   - Nếu $CR > 0.10$: Ma trận không nhất quán, hệ thống khóa bước tính TOPSIS và yêu cầu chuyên gia điều chỉnh lại phán đoán.

---

## 2. Phương pháp TOPSIS (Technique for Order Preference by Similarity to Ideal Solution)

Phương pháp TOPSIS của Hwang & Yoon xếp hạng các nhà cung cấp dựa trên nguyên lý: phương án tối ưu nhất phải có khoảng cách hình học ngắn nhất tới Giải pháp lý tưởng dương ($PIS$) và khoảng cách xa nhất tới Giải pháp lý tưởng âm ($NIS$).

### 2.1. Quy trình 6 bước chuẩn hóa

Gọi ma trận đánh giá ban đầu là $X = [x_{ij}]_{m \times n}$ với $m$ nhà cung cấp ($i = 1, \dots, m$) và $n$ tiêu chí ($j = 1, \dots, n$).

#### Bước 1: Chuẩn hóa vector (Vector Normalization)
Để đưa các tiêu chí có đơn vị đo khác nhau về cùng thang đo không thứ nguyên $[0, 1]$:
$$r_{ij} = \frac{x_{ij}}{\sqrt{\sum_{k=1}^m x_{kj}^2}}$$

> **Quy tắc xử lý biên:** Nếu một cột tiêu chí có toàn bộ giá trị $x_{kj} = 0$ hoặc bằng nhau (phương sai bằng 0), mẫu số bằng 0. Hệ thống gán $r_{ij} = 0$ cho toàn bộ cột và ghi cảnh báo rằng tiêu chí này không có khả năng phân biệt giữa các nhà cung cấp, thay vì làm sập ứng dụng.

#### Bước 2: Tạo ma trận chuẩn hóa có trọng số (Weighted Normalized Matrix)
Nhân giá trị chuẩn hóa với trọng số $w_j$ nhận được từ bước AHP:
$$v_{ij} = w_j \cdot r_{ij} \quad \text{với } \sum_{j=1}^n w_j = 1$$

#### Bước 3: Xác định Giải pháp lý tưởng dương ($PIS - A^+$) và âm ($NIS - A^-$)
Tùy thuộc vào bản chất của từng tiêu chí là **Hưởng lợi (Benefit - càng cao càng tốt)** hay **Chi phí (Cost - càng thấp càng tốt)**:

$$v_j^+ = \begin{cases} 
\max_{i} v_{ij} & \text{nếu } j \in \text{Benefit} \\
\min_{i} v_{ij} & \text{nếu } j \in \text{Cost}
\end{cases}$$

$$v_j^- = \begin{cases} 
\min_{i} v_{ij} & \text{nếu } j \in \text{Benefit} \\
\max_{i} v_{ij} & \text{nếu } j \in \text{Cost}
\end{cases}$$

#### Bước 4: Tính khoảng cách hình học Euclid
Khoảng cách từ nhà cung cấp $i$ tới giải pháp lý tưởng dương và âm:
$$D_i^+ = \sqrt{\sum_{j=1}^n (v_{ij} - v_j^+)^2}$$
$$D_i^- = \sqrt{\sum_{j=1}^n (v_{ij} - v_j^-)^2}$$

#### Bước 5: Tính hệ số tương đồng (Relative Closeness Coefficient - $CC_i$)
$$CC_i = \frac{D_i^-}{D_i^+ + D_i^-} \quad (0 \le CC_i \le 1)$$
- $CC_i \to 1$: Nhà cung cấp càng tiệm cận giải pháp hoàn hảo.
- $CC_i \to 0$: Nhà cung cấp càng gần mức tồi tệ nhất.

> **Quy tắc xử lý biên ($D_i^+ + D_i^- = 0$):** Xảy ra khi tất cả các nhà cung cấp có cùng số điểm trên mọi tiêu chí. Hệ thống kiểm tra tối thiểu 2 nhà cung cấp và đánh dấu trạng thái `IsIndistinguishable = true` kèm thông báo phân tích rõ ràng.

#### Bước 6: Xếp hạng Nhà cung cấp (Standard Competition Ranking)
Nhà cung cấp có $CC_i$ cao nhất được xếp hạng 1.
Khi có hai hay nhiều nhà cung cấp có cùng $CC_i$ (hòa điểm), hệ thống áp dụng quy chuẩn **Standard Competition Ranking ("1224" ranking)**:
- Ví dụ: Điểm số của 4 nhà cung cấp là 0.85, 0.72, 0.72, 0.60 thì thứ hạng tương ứng là **1, 2, 2, 4** (thay vì 1, 2, 3, 4 làm sai lệch bản chất bình đẳng).

---

## 3. Phân tích Độ nhạy (Sensitivity Analysis)

Để tăng cường độ tin cậy khi bảo vệ đồ án và hỗ trợ hội đồng đánh giá rủi ro ra quyết định, hệ thống triển khai thuật toán phân tích độ nhạy dựa trên biến thiên trọng số:

1. **Kịch bản biến thiên:** Với mỗi tiêu chí $k$, trọng số $w_k$ lần lượt thay đổi theo 4 mức độ:
   $$\delta \in \{-20\%, -10\%, +10\%, +20\%\}$$
   $$w_k' = w_k \times (1 + \delta)$$
   *(Được giới hạn trong khoảng $[0.001, 0.999]$ để tránh triệt tiêu).*

2. **Tái cân bằng trọng số:** Để tổng trọng số luôn bảo toàn đúng bằng 1.0, phần trọng số còn lại $(1 - w_k')$ được phân bổ tỷ lệ thuận cho các tiêu chí còn lại ($j \neq k$):
   $$w_j' = w_j \times \frac{1 - w_k'}{1 - w_k} \quad (\forall j \neq k)$$

3. **Đánh giá tính ổn định (Robustness):**
   - Với mỗi kịch bản, chạy lại quy trình TOPSIS để xác định nhà cung cấp dẫn đầu (#1 mới).
   - Nếu qua toàn bộ các kịch bản, nhà cung cấp #1 không đổi $\rightarrow$ Quyết định đạt độ vững bền $100\%$ (`IsOverallRobust = true`).
   - Nếu có kịch bản làm đổi ngôi vị trí #1 $\rightarrow$ Hệ thống cảnh báo các tiêu chí nhạy cảm và tính toán tỷ lệ vững bền `%`.

---

## 4. Ví dụ Số Thực tế & Đối chiếu Độc lập (Python vs C#)

Tập dữ liệu kiểm thử độc lập được tính bằng thư viện NumPy (`tools/verify/verify_mcdm.py`), khớp tuyệt đối với test tự động trong `SupplierSelectionDSS.Tests`.

### 4.1. Dữ liệu đầu vào

- **3 Nhà cung cấp:** S1, S2, S3
- **4 Tiêu chí:**
  - $C_1$: Chất lượng kỹ thuật (Benefit, $w_1 = 0.40$)
  - $C_2$: Giá cả (Cost, $w_2 = 0.30$)
  - $C_3$: Thời gian giao hàng (Cost, $w_3 = 0.20$)
  - $C_4$: Dịch vụ hỗ trợ (Benefit, $w_4 = 0.10$)

Ma trận quyết định $X$:
$$X = \begin{bmatrix}
80.0 & 50.0 & 10.0 & 90.0 \\
70.0 & 40.0 & 15.0 & 80.0 \\
90.0 & 60.0 & 20.0 & 70.0
\end{bmatrix}$$

### 4.2. Kết quả tính toán chi tiết

1. **Độ dài vector chuẩn hóa từng cột:**
   - Cột 1: $\sqrt{80^2 + 70^2 + 90^2} = \sqrt{19400} \approx 139.283883$
   - Cột 2: $\sqrt{50^2 + 40^2 + 60^2} = \sqrt{7700} \approx 87.749644$
   - Cột 3: $\sqrt{10^2 + 15^2 + 20^2} = \sqrt{725} \approx 26.925824$
   - Cột 4: $\sqrt{90^2 + 80^2 + 70^2} = \sqrt{19400} \approx 139.283883$

2. **Ma trận chuẩn hóa vector $R$:**
   $$R \approx \begin{bmatrix}
   0.574367 & 0.569803 & 0.371391 & 0.646162 \\
   0.502571 & 0.455842 & 0.557086 & 0.574367 \\
   0.646162 & 0.683763 & 0.742781 & 0.502571
   \end{bmatrix}$$

3. **Ma trận có trọng số $V$ ($w = [0.4, 0.3, 0.2, 0.1]$):**
   $$V \approx \begin{bmatrix}
   0.229747 & 0.170941 & 0.074278 & 0.064616 \\
   0.201028 & 0.136753 & 0.111417 & 0.057437 \\
   0.258465 & 0.205129 & 0.148556 & 0.050257
   \end{bmatrix}$$

4. **Giải pháp lý tưởng $PIS$ ($A^+$) và $NIS$ ($A^-$):**
   - $PIS = [\max(C_1), \min(C_2), \min(C_3), \max(C_4)] = [0.258465, 0.136753, 0.074278, 0.064616]$
   - $NIS = [\min(C_1), \max(C_2), \max(C_3), \min(C_4)] = [0.201028, 0.205129, 0.148556, 0.050257]$

5. **Khoảng cách và hệ số tương đồng ($CC_i$):**
   - **S1:** $D^+ \approx 0.044634$, $D^- \approx 0.089454$, $CC_1 \approx 0.667132 \rightarrow$ **Hạng 1**
   - **S2:** $D^+ \approx 0.068809$, $D^- \approx 0.078278$, $CC_2 \approx 0.532191 \rightarrow$ **Hạng 2**
   - **S3:** $D^+ \approx 0.101740$, $D^- \approx 0.057437$, $CC_3 \approx 0.360838 \rightarrow$ **Hạng 3**

*Sai số giữa C# và NumPy: $< 10^{-6}$ (đạt độ chính xác tuyệt đối).*

---

## 5. Hội Đồng Đa Chuyên Gia — Group AHP (AIJ) & Độ Đồng Thuận ($\sigma_{ij}$)

Hệ thống hỗ trợ song song hai chế độ cho mỗi đợt đánh giá: **Single AHP** (một ma trận chung) và **Multi-Expert Group AHP** ($\ge 2$ chuyên gia được phân công với trọng số biểu quyết $w^{(k)} > 0$).

### 5.1. Tổng hợp phán đoán cá nhân theo AIJ (Aggregation of Individual Judgments)
Chuẩn hóa trọng số chuyên gia $\alpha_k = \frac{w^{(k)}}{\sum_{m=1}^{K} w^{(m)}}$. Với mỗi cặp tiêu chí $(i, j)$ ở tam giác trên, giá trị đồng thuận tổng hợp được tính bằng **Trung bình nhân có trọng số (Weighted Geometric Mean)**:
$$a_{ij}^{(G)} = \exp\left(\sum_{k=1}^{K} \alpha_k \ln a_{ij}^{(k)}\right), \qquad a_{ji}^{(G)} = \frac{1}{a_{ij}^{(G)}}$$

Tính chất nghịch đảo $a_{ij}^{(G)} \cdot a_{ji}^{(G)} = 1$ được bảo toàn tuyệt đối trước khi đưa ma trận $[a_{ij}^{(G)}]$ vào chu trình RGMM để tính trọng số nhóm $w_j^{(G)}$ và tỷ số nhất quán $CR^{(G)} \le 0.10$.

### 5.2. Chỉ số Phân tán Hình học ($\sigma_{ij}$) & Điểm Đồng thuận Hội đồng
Mức độ phân tán ý kiến giữa $K$ chuyên gia trên từng cặp $(i, j)$ được đo bằng độ lệch chuẩn hình học có trọng số:
$$\sigma_{ij} = \exp\left(\sqrt{\sum_{k=1}^{K} \alpha_k \left(\ln a_{ij}^{(k)} - \ln a_{ij}^{(G)}\right)^2}\right)$$
- **Cảnh báo bất đồng cao:** Những cặp có $\sigma_{ij} > 1.5$ được gắn cờ thảo luận lại.
- **Điểm đồng thuận tổng thể (%):** $\text{Consensus (\%)} = 100 \cdot \text{clamp}\left(1 - \frac{\ln \bar{\sigma}}{\ln 9}, 0, 1\right)$ với $\bar{\sigma}$ là trung bình nhân của $\sigma_{ij}$ trên toàn tam giác trên.

---

## 6. Đối Chiếu Đa Phương Pháp MCDM & Ngưỡng Trọng Số Tới Hạn

Trên màn hình Decision Result, hệ thống tự động đối chiếu xếp hạng nền **AHP-TOPSIS** với 3 biến thể độc lập để giảm thiên lệch chủ quan và kiểm tra độ nhạy quyết định (`McdmCrossValidationService`):

### 6.1. Trọng số Khách quan Shannon Entropy & Trọng số Lai Hybrid 50/50
- **Shannon Entropy ($w_j^{\text{Ent}}$):** Chuẩn hóa miền $[0, 1]$ theo đúng chiều `Benefit`/`Cost` của từng cột tiêu chí $j$: $y_{ij} = \frac{x_{ij} - x_j^{\min}}{x_j^{\max} - x_j^{\min}}$ (hoặc nghịch đảo với `Cost`). Xác suất $p_{ij} = \frac{y_{ij}}{\sum_i y_{ij}}$, entropy $e_j = -\frac{1}{\ln m}\sum_i p_{ij}\ln p_{ij}$, độ phân kỳ $d_j = 1 - e_j$, và $w_j^{\text{Ent}} = \frac{d_j}{\sum_k d_k}$ (các cột phương sai bằng 0 nhận $w_j^{\text{Ent}} = 0$).
- **Hybrid 50/50 ($w_j^{\text{Hyb}}$):** $w_j^{\text{Hyb}} = 0.5 \cdot w_j^{\text{AHP}} + 0.5 \cdot w_j^{\text{Ent}}$ (chuẩn hóa lại tổng bằng 1).

### 6.2. Xếp hạng Thỏa hiệp VIKOR ($v = 0.5$)
Với $f_j^*$ là giá trị tốt nhất và $f_j^-$ là giá trị tệ nhất trên cột $j$:
$$S_i = \sum_{j=1}^{n} w_j \frac{f_j^* - x_{ij}}{f_j^* - f_j^-}, \qquad R_i = \max_{j} \left(w_j \frac{f_j^* - x_{ij}}{f_j^* - f_j^-}\right)$$
$$Q_i = v \frac{S_i - S^*}{S^- - S^*} + (1 - v) \frac{R_i - R^*}{R^- - R^*}$$
Hệ thống kiểm tra đồng thời điều kiện **$C_1$ (Acceptable Advantage):** $Q(A^{(2)}) - Q(A^{(1)}) \ge \frac{1}{m - 1}$ và **$C_2$ (Acceptable Stability):** $A^{(1)}$ đứng đầu theo $S$ hoặc $R$ để xác định tập phương án thỏa hiệp (`InCompromiseSet`).

### 6.3. Tương quan Hạng Spearman ($\rho$) & Kendall ($\tau_b$)
Mức đồng thuận thứ tự giữa **AHP-TOPSIS** với **VIKOR**, **Hybrid TOPSIS**, và **Entropy TOPSIS** được đo bằng hệ số tương quan hạng có xử lý đồng hạng **Spearman $\rho$** và **Kendall $\tau_b$**.

### 6.4. Ngưỡng Trọng số Tới hạn (Critical Weight Thresholds)
Với từng tiêu chí $k$, thuật toán quét và tinh chỉnh bằng **phương pháp chia đôi (bisection — 28 vòng lặp)** trên miền $[0.001, 0.999]$ (tái cân bằng tỷ lệ các tiêu chí còn lại) để xác định điểm cận dưới và cận trên nhỏ nhất làm thay đổi nhà cung cấp hạng `#1` của TOPSIS, phân loại mức độ nhạy cảm thành *Highly Sensitive*, *Moderately Sensitive*, *Robust*, hoặc *Immune (No Reversal)*.

---

## 7. Phản hồi Thông minh AHP, Phát hiện Thiên lệch Hội đồng & Phân loại Rủi ro Nhà cung cấp

### 7.1. Phát hiện Chu trình Bắc cầu AHP (Transitivity Cycles) & Chiếu Ma trận Saaty Nhất quán
- **Phát hiện mâu thuẫn bắc cầu bậc 3:** Với mọi bộ ba tiêu chí $(i, j, k)$, sai lệch bắc cầu theo thang logarit là:
  $$\Delta \ln_{ijk} = \left|\ln(a_{ij}) + \ln(a_{jk}) - \ln(a_{ik})\right|$$
  Hệ thống xác định bộ ba vi phạm bắc cầu về chiều ưu tiên khi hai cặp đầu cùng ưu tiên theo một hướng nhưng cặp tổng hợp bị đảo ngược mạnh, phân loại mức độ *High* ($\Delta \ln \ge \ln 4.5$) hoặc *Moderate*.
- **Chiếu ma trận Saaty từ trọng số gợi ý (`ProjectWeightsToConsistentSaatyMatrix`):** Khi `AiCopilotService` gợi ý hoặc chỉnh sửa vector trọng số $w = (w_1, \dots, w_n)$, từng cặp $(i, j)$ được lượng tử hóa về thang Saaty rời rạc gần nhất theo khoảng cách logarit. Nếu $CR > 0.10$, hệ thống làm mịn dần vector trọng số về phân phối đều cho đến khi $CR \le 0.10$.

### 7.2. Chỉ số Phân kỳ Hội đồng Chuyên gia ($D_k$ — Group AHP Bias Diagnostics)
Trong chế độ Group AHP, từng chuyên gia $k$ đã nộp ma trận hợp lệ được đối chiếu với ma trận đồng thuận AIJ $[a_{ij}^{(G)}]$ bằng sai số căn phương trung bình logarit (RMS Log-Divergence) trên tam giác trên:
$$D_k = \sqrt{\frac{2}{n(n-1)} \sum_{1 \le i < j \le n} \left(\ln a_{ij}^{(k)} - \ln a_{ij}^{(G)}\right)^2}$$
- **Phân ngưỡng cảnh báo (`BiasAlertLevel`):**
  - `Aligned`: $D_k < \ln(1.75) \approx 0.5596$
  - `Moderate Divergence`: $\ln(1.75) \le D_k < \ln(2.5)$
  - `High Divergence`: $D_k \ge \ln(2.5) \approx 0.9163$
- Hệ thống đồng thời đo **tỷ lệ phán đoán cực đoan** (`ExtremeJudgmentPercent`, số cặp có $a_{ij}^{(k)} \ge 7$ hoặc $\le 1/7$) và độ lệch trọng số lớn nhất trên từng tiêu chí để hỗ trợ Chủ tọa thảo luận hiệu chỉnh.

### 7.3. Dự báo Xu hướng OLS & Bộ Phân loại Rủi ro Nhà cung cấp (`0..100`)
Cho chuỗi lịch sử $K$ đợt xếp hạng của một nhà cung cấp $y_0, y_1, \dots, y_{K-1}$ ($y_t = CC_t \in [0, 1]$):
- Nếu $K = 0$: điểm rủi ro `0`, nhãn **`Unrated (New)`**.
- Nếu $K \ge 2$: ước lượng hồi quy tuyến tính OLS ($\hat{y}_t = \beta_0 + \beta_1 t$) dự báo $CC_{t+1} = \text{clamp}(\beta_0 + \beta_1 K, 0, 1)$ và độ lệch chuẩn tổng thể $\sigma = \sqrt{\frac{1}{K}\sum_t (y_t - \bar{y})^2}$.
- **Điểm Rủi ro Tổng hợp (`RiskScore` $\in [0, 100]$):** Tổng hợp 4 thành phần:
  1. **Mức Closeness hiệu dụng ($0..40$):** dựa trên $C_{\text{eff}} = 0.6 y_{K-1} + 0.4 \bar{y}$.
  2. **Quỹ đạo & Độ biến động ($0..25$):** độ dốc âm $-\beta_1$ ($0..15$) + độ biến động $\sigma$ ($0..10$).
  3. **Suy giảm chuẩn tiêu chí ($0..25$):** tỷ lệ tiêu chí `"Needs Attention"` và mức hụt sâu nhất so với trung bình cùng đợt.
  4. **Tỷ lệ thắng thầu ($0..10$):** bổ sung rủi ro khi tỷ lệ phê duyệt dưới $50\%$.
- **Phân tầng cảnh báo:** **`Low Risk`** ($\le 32$), **`Moderate Risk`** ($33..60$), **`High Risk`** ($> 60$).

---

## 8. Tối ưu Phân bổ Đơn hàng Đa nguồn (Multi-Sourcing LP) & Phản hồi KPI Sau Hợp đồng

### 8.1. Mô hình Quy hoạch Tuyến tính Two-Phase Simplex (`OrderAllocationService`)
Cho $m$ nhà cung cấp đã xếp hạng TOPSIS với hệ số gần đúng $CC_i \in [0, 1]$, đơn giá $p_i$, thời gian giao hàng $t_i$, sàn cam kết tối thiểu $L_i$, trần năng lực cung ứng $U_i$, tổng nhu cầu $D > 0$, và trần tỷ trọng đa dạng hóa $s_{\max} \in [5\%, 100\%]$:
- Trần hữu hiệu mỗi nhà cung cấp: $U_i^{\text{eff}} = \min\!\left(U_i,\; \frac{s_{\max}}{100} D\right)$.
- **Hàm mục tiêu (Total Value of Purchasing — TVP):**
  $$\max_{Q_1, \dots, Q_m} \; Z_{\text{TVP}} = \sum_{i=1}^{m} CC_i \, Q_i$$
- **Hệ ràng buộc:**
  1. Đáp ứng đủ nhu cầu: $\sum_{i=1}^{m} Q_i = D$.
  2. Giới hạn sàn – trần: $L_i \le Q_i \le U_i^{\text{eff}} \quad (\forall i = 1 \dots m)$.
  3. Trần ngân sách (tùy chọn $B > 0$): $\sum_{i=1}^{m} p_i \, Q_i \le B$.
  4. Thời gian giao hàng bình quân gia quyền tối đa (tùy chọn $\bar{t}_{\max} > 0$): $\sum_{i=1}^{m} t_i \, Q_i \le \bar{t}_{\max} D$.
- Bộ giải `SolveLpCore` thực hiện phép tịnh tiến $x_i = Q_i - L_i \ge 0$, chạy **Two-Phase Simplex** dùng biến giả $a_0$ ở Pha I để xác định tính khả thi (kèm lý do chẩn đoán nếu vô nghiệm) và áp dụng **quy tắc Bland** chống lặp xoay vòng ở cả Pha I và Pha II.

### 8.2. Chỉ số Tập trung Herfindahl-Hirschman (`HHI`) & Đối chuẩn Đơn nguồn
Gọi $s_i = 100 \cdot Q_i / D$ (%) là tỷ trọng sản lượng phân bổ cho nhà cung cấp $i$:
$$\text{HHI} = \sum_{i:\, Q_i > 10^{-3}} s_i^2 \in (0,\, 10000]$$
- Phân tầng mức độ tập trung nguồn cung: **`Diversified`** ($\text{HHI} < 5000$), **`Moderate Concentration`** ($5000 \le \text{HHI} \le 7500$), **`High Concentration`** ($\text{HHI} > 7500$).
- Kết quả đa nguồn được đối chiếu trực tiếp với kịch bản **Single-Source Rank #1** ($Q_{\text{best}} = D$) thông qua `TvpRetentionPercent` và `CostDeltaVsSingleSource`.

### 8.3. Điểm KPI Thực thi Sau Hợp đồng & Vòng Hồi tiếp Rủi ro (`PostContractReviewService`)
Với mỗi lần nghiệm thu hợp đồng trên đợt `Completed`, điểm KPI thực thi tổng hợp (thang `0..100`) được xác định:
$$\text{KPI}_{\text{overall}} = 0.35\,\text{OTD} + 0.35\,\text{QA} + 0.20\,\text{PC} + 0.10\,(10 \cdot \text{SR})$$
trong đó $\text{OTD}$ (On-Time Delivery `%`), $\text{QA}$ (Quality Acceptance `%`), $\text{PC}$ (Price Compliance `%`) $\in [0, 100]$ và $\text{SR}$ (Service Responsiveness) $\in [0, 10]$.
- **Điều chỉnh vòng kín trong `SupplierRiskScoringService`:** Khi nhà cung cấp có ít nhất 1 đánh giá hậu hợp đồng, điểm trung bình $\overline{\text{KPI}}$ trực tiếp điều chỉnh `RiskScore`:
  - Nếu $\overline{\text{KPI}} < 75$: cộng phạt tối đa $+15$ điểm rủi ro ($\text{round}(\text{clamp}((75 - \overline{\text{KPI}})/35, 0, 1) \times 15)$).
  - Nếu $\overline{\text{KPI}} \ge 90$: trừ thưởng tối đa $-6$ điểm rủi ro ($\text{round}(\text{clamp}((\overline{\text{KPI}} - 90)/10, 0, 1) \times 6)$).
  - Cập nhật lại phân tầng `RiskBand` (`Low Risk` / `Moderate Risk` / `High Risk`).
