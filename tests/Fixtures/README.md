# Test Fixtures

此目录用于放置 **合成 DICOM 测试样本** 及其生成器说明（M0-T3 建立）。

## 规则

- 禁止提交真实患者数据或含真实 PHI 的文件。
- 大型 DICOM 样本、生成产物与临时测试数据不提交仓库（见根目录 `.gitignore`）。
- 合成样本必须可由脚本/单元测试确定性重建，并在测试报告中记录生成参数与预期校验值。
- 所有合成样本使用固定假名与固定 UID 根，不包含任何真实患者信息。

## 生成器

生成器位于 `src/ImagingFlow.Gateway.Modules/Dicom/SyntheticDicomFixtureGenerator.cs`，由单元测试
`tests/UnitTests/Dicom/SyntheticDicomFixtureGeneratorTests.cs` 覆盖。

默认参数（`SyntheticDicomFixtureSpec`）：

| 参数 | 默认值 | 说明 |
|---|---|---|
| `FixtureKey` | `synthetic-secondary-capture-64x64` | 决定确定性 UID 根 |
| `Width` | `64` | 像素宽度（JPEG 2000 编码要求足够尺寸，建议 ≥ 64） |
| `Height` | `64` | 像素高度 |
| `TransferSyntax` | `ExplicitVRLittleEndian` | 支持 Explicit/Implicit VR LE、JPEG 2000 Lossless、JPEG-LS Lossless、RLE Lossless、JPEG Baseline (Process 1) |

固定合成元数据：

- `PatientName`: `SYNTHETIC^TEST`
- `PatientID`: `SYN-0001`
- `AccessionNumber`: `SYN-ACC-0001`
- `PatientBirthDate`: `19700101`
- `PatientSex`: `O`
- `StudyDate` / `StudyTime`: `20260101` / `120000`
- `Modality`: `OT`
- `Manufacturer`: `ImagingFlow Synthetic`
- `SOPClassUID`: `1.2.840.10008.5.1.4.1.1.7`（Secondary Capture Image Storage）
- `PhotometricInterpretation`: `MONOCHROME2`，8-bit，单帧
- `ImplementationVersionName`: `IFGW_SYNTH_1`
- `SourceApplicationEntityTitle`: `SYNTHETIC_SCU`

像素数据由确定性公式 `(index * 37 + 11) % 256` 生成。

## 确定性 UID（默认 FixtureKey）

- UID 根：`2.25.13961874915884477038`
- StudyInstanceUID：`2.25.13961874915884477038.1`
- SeriesInstanceUID：`2.25.13961874915884477038.1.1`
- SOPInstanceUID：`2.25.13961874915884477038.1.1.1`

## 预期文件校验值（默认参数）

| Transfer Syntax UID | 名称 | 大小（字节） | SHA-256 |
|---|---|---|---|
| `1.2.840.10008.1.2.1` | Explicit VR Little Endian | 4914 | `5E7746C4F2DCAC60C8E743105394BA5A9F512215F35F1B816290BD11161B7D97` |
| `1.2.840.10008.1.2.4.90` | JPEG 2000 Lossless | 2552 | `2FA6B404E9BC97C87A11DF40B435FAF5DE5885C9E0F0CA45260A79BC88EF8AE5` |
| `1.2.840.10008.1.2.4.80` | JPEG-LS Lossless | 3394 | `D3DCC4089D07C95C1BCC68EA69DBA0A0BBA32805D85D39CDF138E3872D484673` |
| `1.2.840.10008.1.2.5` | RLE Lossless | 5038 | `F8EA43A7828833219ED0BB23F2943BE3B4307819AFD6C5722C1D1F53073F794F` |
| `1.2.840.10008.1.2.4.50` | JPEG Baseline (Process 1) | 4236 | `CC1DB77244A812AB2CC751F6E15077D4C05384916D12207ECDD9EC3635D8FCCE` |

## 重建方式

单元测试在临时目录中按需生成并校验样本，不向仓库写入二进制文件：

```bash
dotnet test tests/UnitTests/ImagingFlow.Gateway.UnitTests.csproj \
  --configuration Release --filter "FullyQualifiedName~SyntheticDicomFixtureGeneratorTests"
```

## 版本锁定

- `fo-dicom`：`5.2.6`
- `fo-dicom.Codecs`（Efferent Health 跨平台编解码器）：`6.1.3`

版本由 `Directory.Packages.props` 集中管理，并由 `DicomPackageVersionLockTests` 校验。
