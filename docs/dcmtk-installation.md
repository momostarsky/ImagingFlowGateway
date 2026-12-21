# DCMTK 安装与使用说明

DCMTK 仅用于开发、互操作验证与集成测试，不是 Gateway 的运行时依赖。Gateway 运行时使用 fo-dicom 5.2.6 与 fo-dicom.Codecs 6.1.3。

## 1. 安装

### Ubuntu / Debian

```bash
sudo apt-get update
sudo apt-get install -y --no-install-recommends dcmtk
```

本机验证版本：DCMTK 3.6.6（Ubuntu 24.04 仓库版本）。

### 验证安装

```bash
storescu --version
storescp --version
echoscu --version
dcmdump --version
```

### Windows

推荐使用 WSL2（Ubuntu）按上述方式安装，或在 Docker 容器中使用 DCMTK。不要在 Windows 主机上混用不同版本的 DCMTK 工具。

### CI

`.github/workflows/ci.yml` 的 `integration_tests` 作业在 Ubuntu runner 上执行 `sudo apt-get install -y dcmtk`，并验证 `storescu --version`、`storescp --version`、`echoscu --version`。

## 2. 常用工具

| 工具 | 用途 |
|---|---|
| `storescu` | C-STORE SCU，向 Gateway 发送 DICOM 文件 |
| `storescp` | C-STORE SCP，接收 Gateway 转发的对象；也可作为 C-ECHO 响应端 |
| `echoscu` | C-ECHO SCU，验证 DICOM 连通性 |
| `dcmdump` | 打印 DICOM 文件内容，用于比对数据集 |
| `dcm2json` | 将 DICOM 转为 JSON，便于结构化比对 |
| `dcmconv` | 转换 Transfer Syntax |
| `dcmodify` | 修改 DICOM 标签（仅用于合成测试样本） |

> 注意：Ubuntu 的 DCMTK 3.6.6 不包含 `echoscp`。验证 C-ECHO 时使用 `storescp` 作为响应端，或直接对 Gateway 使用 `echoscu`。

## 3. 与 Gateway 互操作

### 3.1 C-ECHO

```bash
echoscu -aet TEST_SCU -aec IMAGINGFLOW 127.0.0.1 11112
```

### 3.2 发送对象到 Gateway（C-STORE SCU）

```bash
storescu -aet TEST_SCU -aec IMAGINGFLOW 127.0.0.1 11112 /path/to/synthetic.dcm
```

### 3.3 接收 Gateway 转发的对象（C-STORE SCP）

```bash
storescp -aet DEST_SCP -od /tmp/dest 11113
```

### 3.4 比对数据集

DCMTK `storescp` 会重写 File Meta（Group 0002：Group Length、Implementation Class UID、Implementation Version Name、Source AE Title），因此源文件与目标文件的字节级 SHA-256 可能不同。验证时应比较数据集内容（非 Group 0002 标签、Pixel Data、UID 与 Transfer Syntax），并单独校验 Gateway Spool 文件哈希与数据库 `checksum` 一致。详见 `docs/verification/m0-t6-dcmtk-loop.md`。

## 4. 合成测试样本

测试样本由 `SyntheticDicomFixtureGenerator` 生成，禁止使用真实患者数据。生成规则、固定元数据与确定性校验和见 `tests/Fixtures/README.md`。
