# PR 说明：光讯特征配准（GxRegistration.Match）修复

> 这份文件是给代码审查用的交流材料，不是运行时代码。若不需要可以随时删除。

## 一、改动范围

- 只改 **1 个文件**：`MyVision/Models/Guangxun/GxRegistration.cs`
- 只改 **1 个方法**：`Match()`，以及它内部的 `Features()`
- **无**接口签名变更、**无**调用方改动、**无**配置/模型包格式变更、**无**新增依赖
- `GxRegistration` 是 `internal static`，改动不涉及对外 API

## 二、现场问题

现场运行光讯检测时报配准失败，原代码不会给出可用结果：

| 工具 | 现象 |
|---|---|
| PaDiM / TIA | `HALCON 特征配准失败：配准内点 5，要求至少 12` |
| 板面元件 / AN1 | `HALCON 特征配准失败：配准内点分布不足或投影形状无效` |

复现结论：**不是环境或模型包问题**。参考图与实拍图之间真实存在可用的对应关系（用 OpenCV SIFT+RANSAC 在同一对图上可得 159~240 个内点、单应接近单位阵），是 HALCON 侧的实现找不到。

## 三、四处改动与动机

### 1. 特征点：`points_harris` → `points_lepetit`

```csharp
// 改前
HOperatorSet.PointsHarris(image, .8, 2, .04, 5, out var rows, out var cols);
// 上限 1400

// 改后
HOperatorSet.PointsLepetit(image, 5, 5, 15, 30, "interpolation", out var rows, out var cols);
// 上限 5000
```

Harris 只在小位移下稳定。实测同一工件的参考图与实拍图仅仅相差几像素平移 + 轻微曝光差异时，Harris 内点也只有 4~9 个。Lepetit 具备旋转与光照不变性，同一对图可稳定给出 500+ 内点。

### 2. 搜索窗口：整幅图 → `clamp(0.05 × 最短边, 40, 100)`

```csharp
// 改前：搜索半径 = 整幅图尺寸
(int)(scale * Math.Max(h, rh)), (int)(scale * Math.Max(w, rw))

// 改后
int tolerance = (int)Math.Clamp(.05 * Math.Min(scaledW, scaledH), 40, 100);
```

这是 AN1 报错的**主要原因**。`rowTolerance/colTolerance` 表示"允许点移动多远去找对应点"，给成整幅图会让匹配彻底退化：板面上有大量同型号电容电阻，每个点都能在别处找到"长得一样"的元件，上千个点的对应关系毫无一致性，单应矩阵变乱，后面的分布/凸性检查必然不过。

AN1 实测（同一对图，仅改搜索窗口）：

| 搜索窗口 | 内点数 |
|---|---|
| 整幅图（原代码） | 5~10 |
| 300 | 26 |
| **100** | **~500** |
| 110~120 | 9~44（塌陷区） |

注意 **110 附近存在塌陷区**，所以上限压在 100，不是随手取的值。

### 3. 新增两道结果校验（本次最重要的部分）

原代码只校验"内点数 ≥ minInliers"。但**内点够不代表解正确**：

- 实测把参考图旋转 180° 当作实拍图输入时，0° 分支用 **31 个内点就"通过"** 了，但该变换把图对齐全错（对齐后 NCC = −0.027，正确解应为 1.000）。
- 这比直接报错更危险：现场会看到"检测完成"，但缺陷位置和判定是错的。

因此新增：

**a) `Similarity()` —— 各向异性判据**

```csharp
double det  = a[0] * a[4] - a[1] * a[3];
double norm = (a[0]*a[0] + a[1]*a[1] + a[3]*a[3] + a[4]*a[4]) / 2;
double ratio = det / norm;              // 相似变换 ≈ ±1
return ratio > .85 && ratio < 1.15;
```

依据：参考图与实拍图出自同一台相机、同一工位，两者之间只可能是近似相似变换（旋转 + 均匀缩放 + 平移）。实测一个误配解给出缩放 1.1 / 0.21、旋转 −100°（强各向异性），此判据可直接拦下。

**b) `Coherence()` —— 对齐后相关性**

把实拍图按候选变换 warp 到参考图尺寸，计算两图的归一化互相关，低于 `0.35` 判为不可信。正确解实测 0.73~0.91，错位解在 0.1 以下，区分度充足。

> 实现注意：HALCON 的 `MultImage` 对 byte 图会**饱和到 255**，统计量完全失真（曾算出 NCC = −1.69 这种越界值）。必须先 `ConvertImageType(..., "real")` 再相乘。

### 4. 旋转分支：由「0° / ±45°」改为「0° / ±45° / 180°」，取相关性最高者

原有 0° 与 ±45° 两级，覆盖不到工件放反（180°）的情况。现改为三级，每个分支成功后再过上面两道校验，取 `Coherence` 最高者。若首个分支即达标（绝大多数情况）会立即 `break`，不产生额外开销。

### 5. 对板面元件（`BMDIANQIYUANJIAN` / AN1 系列）的专门说明

板面元件是**唯一**以 `requireBoardSupport: true`、`minInliers: 10` 调用本方法的路径（`NativeComponentBack.MatchBack`），因此有三点与其它工具不同，审查时请单独看：

**a) 报错文案的由来**

只有这条路径会额外做三项分布检查（4×4 网格覆盖 ≥ 4 格、内点凸包面积 ≥ 8% 画面、投影四角同向）。所以它报的是「配准内点分布不足或投影形状无效」，而不是别的工具那句「配准内点 N，要求至少 12」。三项检查本身**未改动**。

**b) 粗配准的缩放上限不同**

```csharp
double scale = Math.Min(1, (requireBoardSupport ? 1946d : 1200d) / Math.Max(...));
```

板面元件按 1946 px 上限缩放，其它工具 1200 px。AN1 缩放到 1472×1946，也正因为分辨率更高、板上同型号元件又多，搜索窗口给成整幅图时退化得最厉害——这是 AN1 报错的直接原因，也是第 2 条改动（窗口夹到 100）对它最关键的原因。

**c) `Match()` 之后还有一次全分辨率精修**

`MatchBack` 以本方法的返回值作初值，再做 35×35 patch、±6 px 搜索、5×6 网格的相关性精修（需 ≥ 8 个点且覆盖 ≥ 4 格才采用；否则回落到粗配准结果）。所以本次粗配准的变化会经由初值传导到最终变换；若精修不达标，行为与改动前一致（回落粗配准，不报错）。

> 另注：板面元件的参考图来自模型包 `.npz` 里的 `reference` 键（内嵌 PNG，已矫正的锚定图），不是独立 bmp 文件。

## 四、影响面

`GxRegistration` 为 `internal`，全项目只有以下 3 个文件调用 `Match()`：

| 调用方 | 对应工具 / 工件 |
|---|---|
| `GxPartGeometry.cs` | PaDiM / PatchCore —— `tia`、`pd`、`cocjiban` |
| `NativeComponentBack.cs` | 板面元件（**反面视图**）—— `BMDIANQIYUANJIAN*`，即 AN1/AN2/AN3 |
| `NativeDifferenceModel.cs` | 差分 —— `guiguang_diff` |

**不受影响的部分**（已逐一核对）：

- **金线检测**：走 ONNX 分割/随机森林 + OpenCvSharp `Mat`（`GoldWireInspectionResult`、`GoldWireViewModel`），不引用 `Models.Guangxun` 下任何类型，不使用 HALCON 特征配准。
- **板面元件的正面视图**：`NativeComponentModel` 里按 `view.StartsWith("DIANQIYUANJIAN")` 分流，正面走 `MatchFront()` 自己的分块相关，**不调用** `Match()`；只有反面（`BMDIANQIYUANJIAN*`）走 `MatchBack → Match()`。
- **隔离器 `geliqi`、透镜 `toujing`**：在 `GxPartGeometry` 中走非配准分支，不调用 `Match()`。
- 其它 HALCON 工具函数（`Warp` / `Map` / `Product` / `Corners` / `Gray` / `Size`）**均未改动**。

## 五、验证数据

验证方式：用编译产物通过反射直接调用 `GxRegistration.Match`，与软件内的实际调用路径一致（含 `requireBoardSupport` 的分布检查）。

| 用例 | 结果 | 耗时 | 备注 |
|---|---|---|---|
| TIA 实拍 ×3 | 3/3 通过 | 146~166 ms | 缩放 1.00、旋转 ≈0° |
| AN1 实拍 ×2（`board=True`，含分布检查） | 2/2 通过 | 182~193 ms | 缩放 1.00、旋转 ≈0°；参考图取自模型包 `.npz` 的 `reference` 键，与软件内一致 |
| PD 实拍 ×5 | 4/5 通过 | 50~80 ms | 被拒 1 张为图本身难配（SIFT 亦仅 15 内点） |
| 参考图旋转 180°（模拟放反） | 正确拒绝 | — | 不再静默给出错误对齐 |

**与原版对照（同一批图）**：

| 工件 | 改前 | 改后 |
|---|---|---|
| TIA | 3/3 失败 | 3/3 通过 |
| AN1 | 1/2 通过 | 2/2 通过 |
| PD | **4/5 失败** | 4/5 通过 |

改后额外用对齐后 NCC 交叉核对：TIA 前两张 0.73 / 0.72（同时用 SIFT 计算为 0.71 / 0.68，本改动更优）。

## 六、已知残留问题（请审查时一并考虑）

1. **PD 仍有 1 张配不上**（`11.10_2_PD1`），原版同样失败，SIFT 也只能取到 15 个内点，判断为图像本身与参考图差异过大，不是本次改动引入。
2. **失败场景耗时变长**：三个旋转分支都失败时需要约 1.7 s，原版约 1.4 s。成功场景基本持平。
3. **配准结果会变**：由于特征点与搜索窗口都变了，已经建模/验收过的工件的分数与缺陷框位置可能有细微变化。这一点无法在代码层完全避免，建议现场用确认过的 OK/NG 图复跑核对一次。**板面元件要额外注意**：它的最终变换由本次粗配准结果作为初值、再经二次全分辨率精修得到，粗配准变化会传导过去，建议按 OK/NG 板各取几张复跑。
4. `CoherenceFloor = .35` 与 `Similarity` 的 0.85~1.15 是**经验阈值**，在现有 8 类工件上留有余量（正确解 0.73~0.91，错解 ≤0.16），但换镜头/换工位后建议重新核对。

## 七、给审查者的检查清单

如果方便，请重点看这几处：

- [ ] `Coherence()` 的 NCC 公式 `(E[ab] − E[a]E[b]) / (σa·σb)` 实现是否与定义一致，`real` 转换是否覆盖了所有相乘路径
- [ ] `HTuple` 生命周期：`Estimate` 内 `using (matrix)` 后返回 `new HTuple(matrix.DArr)` 的副本是否正确；`best` 在替换与异常路径上是否都被释放
- [ ] 分级重试里的 `break` 条件（`bestScore >= CoherenceFloor`）是否会让更优的分支被跳过，是否可接受
- [ ] `Similarity()` 中 `a[0]..a[4]` 的索引假设（HALCON `HomMat2D` 行优先、作用于 `(Row, Column)`）是否正确
- [ ] 搜索窗口上限 100 对更大靶面/更高分辨率相机是否仍然够用（当前按 `0.05 × 最短边` 且夹在 40~100）
- [ ] 板面元件的三项分布检查（`requireBoardSupport` 分支）本次未改动，新增的 `Similarity` / `Coherence` 与之串联是否会出现"都过严"的组合
- [ ] `Match()` 是纯函数式使用、无静态可变状态，多工位并发调用是否安全

## 八、如何复现验证

若需自行复核内点数据，可脱离软件直接用 HALCON 调算子：

```csharp
HOperatorSet.PointsLepetit(obs, 5, 5, 15, 30, "interpolation", out var r1, out var c1);
HOperatorSet.PointsLepetit(refImg, 5, 5, 15, 30, "interpolation", out var r2, out var c2);
HOperatorSet.ProjMatchPointsRansac(obs, refImg, r1, c1, r2, c2, "ncc", 11, 0, 0,
    tolerance, tolerance, new HTuple(0.0), .72, "normalized_dlt", 2, 23,
    out var matrix, out var m1, out var m2);
// m1.Length 即为内点数
```

> 说明：本次验证用的是本地临时探针工程（未提交到仓库）。如需长期回归，建议后续把这些用例整理成 `tests/` 下的可执行测试，用现场图做基线。
