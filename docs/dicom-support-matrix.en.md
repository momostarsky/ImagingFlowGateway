# ImagingFlow Gateway DICOM SOP Class and Transfer Syntax Support Matrix

**Version:** M1 (2026-12-20)  
**Scope:** ImagingFlow Gateway C-STORE SCP, C-ECHO SCP, C-STORE SCU and C-ECHO SCU.  
**Chinese version:** [dicom-support-matrix.md](dicom-support-matrix.md)  
**Error codes and log fields:** [logging-and-error-codes.md](logging-and-error-codes.md)

---

## 1. Support Principles

- **Strict matrix (default):** only the SOP Classes and standard Transfer Syntaxes listed below are accepted. Everything else is explicitly rejected during association negotiation or object validation, without false success.
- **Legacy compatibility mode (permissive parsing):** disabled by default (`Dicom:Compatibility:PermissiveParsingEnabled = false`). It only applies when explicitly enabled and the Calling AE Title is in the `AllowedCallingAeTitles` allow-list (scoped per node/source), and writes a `PERMISSIVE_PARSING_USED` audit event to the `audit_event` table. If auditing fails, the gateway fails closed (rejects the association or returns C-STORE `C000`).
- Verification (C-ECHO) is always negotiated only with Explicit VR Little Endian and Implicit VR Little Endian and is unaffected by permissive mode.
- Unlisted SOP Classes are rejected with Presentation Context `RejectAbstractSyntaxNotSupported` or C-STORE `0122` (`UNSUPPORTED_SOP_CLASS`). Unsupported Transfer Syntaxes are rejected with `RejectTransferSyntaxesNotSupported` or C-STORE `C000` (`UNSUPPORTED_TRANSFER_SYNTAX`).

---

## 2. SOP Class Support Matrix (43 Storage SOP Classes + Verification)

| # | SOP Class Name | SOP Class UID |
|---|---|---|
| 1 | Computed Radiography Image Storage | `1.2.840.10008.5.1.4.1.1.1` |
| 2 | Digital X-Ray Image Storage - For Presentation | `1.2.840.10008.5.1.4.1.1.1.1` |
| 3 | Digital X-Ray Image Storage - For Processing | `1.2.840.10008.5.1.4.1.1.1.1.1` |
| 4 | Digital Mammography X-Ray Image Storage - For Presentation | `1.2.840.10008.5.1.4.1.1.1.2` |
| 5 | Digital Mammography X-Ray Image Storage - For Processing | `1.2.840.10008.5.1.4.1.1.1.2.1` |
| 6 | CT Image Storage | `1.2.840.10008.5.1.4.1.1.2` |
| 7 | Enhanced CT Image Storage | `1.2.840.10008.5.1.4.1.1.2.1` |
| 8 | MR Image Storage | `1.2.840.10008.5.1.4.1.1.4` |
| 9 | Enhanced MR Image Storage | `1.2.840.10008.5.1.4.1.1.4.1` |
| 10 | Ultrasound Image Storage | `1.2.840.10008.5.1.4.1.1.6.1` |
| 11 | Enhanced US Volume Storage | `1.2.840.10008.5.1.4.1.1.6.2` |
| 12 | Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7` |
| 13 | Multi-frame Grayscale Byte Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7.2` |
| 14 | Multi-frame Grayscale Word Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7.3` |
| 15 | Multi-frame True Color Secondary Capture Image Storage | `1.2.840.10008.5.1.4.1.1.7.4` |
| 16 | X-Ray Angiographic Image Storage | `1.2.840.10008.5.1.4.1.1.12.1` |
| 17 | Enhanced XA Image Storage | `1.2.840.10008.5.1.4.1.1.12.1.1` |
| 18 | X-Ray Radiofluoroscopic Image Storage | `1.2.840.10008.5.1.4.1.1.12.2` |
| 19 | Nuclear Medicine Image Storage | `1.2.840.10008.5.1.4.1.1.20` |
| 20 | Positron Emission Tomography Image Storage | `1.2.840.10008.5.1.4.1.1.128` |
| 21 | RT Dose Storage | `1.2.840.10008.5.1.4.1.1.481.2` |
| 22 | RT Structure Set Storage | `1.2.840.10008.5.1.4.1.1.481.3` |
| 23 | RT Plan Storage | `1.2.840.10008.5.1.4.1.1.481.5` |
| 24 | Grayscale Softcopy Presentation State Storage | `1.2.840.10008.5.1.4.1.1.11.1` |
| 25 | Segmentation Storage | `1.2.840.10008.5.1.4.1.1.66.4` |
| 26 | Basic Text SR Storage | `1.2.840.10008.5.1.4.1.1.88.11` |
| 27 | Enhanced SR Storage | `1.2.840.10008.5.1.4.1.1.88.22` |
| 28 | Comprehensive SR Storage | `1.2.840.10008.5.1.4.1.1.88.33` |
| 29 | Key Object Selection Document Storage | `1.2.840.10008.5.1.4.1.1.88.59` |
| 30 | Encapsulated PDF Storage | `1.2.840.10008.5.1.4.1.1.104.1` |
| 31 | VL Photographic Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.4` |
| 32 | VL Whole Slide Microscopy Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.6` |
| 33 | Video Endoscopic Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.1.1` |
| 34 | Ophthalmic Photography 8 Bit Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.5.1` |
| 35 | Ophthalmic Tomography Image Storage | `1.2.840.10008.5.1.4.1.1.77.1.5.4` |
| 36 | Breast Tomosynthesis Image Storage | `1.2.840.10008.5.1.4.1.1.13.1.3` |
| 37 | Parametric Map Storage | `1.2.840.10008.5.1.4.1.1.30` |
| 38 | Spatial Registration Storage | `1.2.840.10008.5.1.4.1.1.66.1` |
| 39 | Deformable Spatial Registration Storage | `1.2.840.10008.5.1.4.1.1.66.3` |
| 40 | Raw Data Storage | `1.2.840.10008.5.1.4.1.1.66` |
| 41 | General ECG Waveform Storage | `1.2.840.10008.5.1.4.1.1.9.1.2` |
| 42 | 12-lead ECG Waveform Storage | `1.2.840.10008.5.1.4.1.1.9.1.1` |
| 43 | Hemodynamic Waveform Storage | `1.2.840.10008.5.1.4.1.1.9.2.1` |

**Verification SOP Class:** `1.2.840.10008.1.1` (C-ECHO, Explicit VR LE / Implicit VR LE only).

---

## 3. Transfer Syntax Support Matrix

### 3.1 Strict Support (6 Transfer Syntaxes)

| Transfer Syntax | UID | Usage |
|---|---|---|
| Explicit VR Little Endian | `1.2.840.10008.1.2.1` | Default interchange and storage |
| Implicit VR Little Endian | `1.2.840.10008.1.2` | Legacy device compatibility |
| JPEG 2000 Lossless | `1.2.840.10008.1.2.4.90` | Lossless encoded transfer |
| JPEG-LS Lossless | `1.2.840.10008.1.2.4.80` | Lossless encoded transfer |
| RLE Lossless | `1.2.840.10008.1.2.5` | Lossless encoded transfer |
| JPEG Baseline (Process 1) | `1.2.840.10008.1.2.4.50` | Lossy/legacy device compatibility |

The codecs above are provided by the version-locked `fo-dicom.Codecs` (Efferent Health) package, with availability verified at startup.

### 3.2 Permissive Parsing Support (disabled by default, allow-listed Calling AE Titles only)

| Transfer Syntax | UID | Notes |
|---|---|---|
| Deflated Explicit VR Little Endian | `1.2.840.10008.1.2.1.99` | Legacy compressed syntax |
| JPEG Lossless, Non-Hierarchical (Process 2 & 4) | `1.2.840.10008.1.2.4.57` | Legacy lossless JPEG |
| JPEG Lossless, Non-Hierarchical (Process 14) | `1.2.840.10008.1.2.4.70` | Legacy lossless JPEG |

- `Dicom:Compatibility:AllowedTransferSyntaxUids` can explicitly override the default permissive list (known UIDs only).
- Permissive mode applies only to allow-listed Calling AE Titles and is enforced consistently during association negotiation and object validation.
- Every permissive use is audited: resource `association:{CallingAe}` at association time and `dicom_object:{SopInstanceUid}` at object time; action `PERMISSIVE_PARSING_USED`; outcome `Success`.
- If audit writing fails or no audit writer is configured, the gateway fails closed (association rejected; C-STORE `C000` with temporary file cleanup).

### 3.3 Other Transfer Syntaxes

Any Transfer Syntax not listed above is rejected (`UNSUPPORTED_TRANSFER_SYNTAX` / `RejectTransferSyntaxesNotSupported`) and is never implicitly accepted.

---

## 4. Configuration

```json
{
  "Dicom": {
    "Compatibility": {
      "PermissiveParsingEnabled": false,
      "AllowedCallingAeTitles": [],
      "AllowedTransferSyntaxUids": []
    }
  }
}
```

Environment variables: `Dicom__Compatibility__PermissiveParsingEnabled`, `Dicom__Compatibility__AllowedCallingAeTitles__0`, `Dicom__Compatibility__AllowedTransferSyntaxUids__0`.

Validation rules: enabling permissive mode requires at least one Calling AE Title; AE Titles must not exceed 16 characters; Transfer Syntax UIDs must be valid and known.

---

## 5. Verification Evidence

- **Unit tests:** `tests/UnitTests/Dicom/DicomCompatibilityTests.cs` (policy default-off/allow-list/Calling-AE scoping/explicit syntax override, association negotiation, object validation, SCP default rejection, allow-listed caller acceptance with audit, fail-closed audit failure), `DicomStructuredLoggingTests.cs` (correlation ID, error code, PHI redaction), and `DicomOptionsTests.cs` / `GatewayHostConfigurationTests.cs` / `EnvironmentConfigurationTests.cs` (configuration defaults, binding and validation).
- **Integration tests:** `tests/IntegrationTests/EndToEnd/DicomCompatibilityAndBidirectionalTests.cs` (COMPAT-001: default-off rejects Deflated Explicit VR LE; allow-listed caller accepts and produces audit events; non-allow-listed caller is rejected with no audit; fo-dicom SCU to Gateway SCP; Gateway SCU to DCMTK `storescp` bidirectional transfer).
- **DCMTK / fo-dicom bidirectional:** DCMTK `storescu` / `echoscu` to Gateway SCP; Gateway API/SCU to DCMTK `storescp` / `echoscp` (C-ECHO); plus fo-dicom SCU to Gateway SCP and Gateway SCU (fo-dicom implementation) to DCMTK `storescp` above.
- **Docker image:** build and in-container DICOM communication verified by `scripts/dev/verify-docker.sh`.

Detailed execution records and reports are archived under `docs/verification/` (M1-T5/T6) and `artifacts/verification/`.
