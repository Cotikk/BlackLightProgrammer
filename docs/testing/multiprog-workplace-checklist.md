# Inventronics Multi Programmer — İş Yeri Donanım Test Listesi (`EUM` Serisi)

Bu liste, `BlackLightProgrammer.Adapter.MultiProg` adaptörünün iş yerindeki gerçek **Inventronics EUM** serisi sürücü ve **PRG-MUL2** programlayıcı üzerinde canlı doğrulaması içindir.

## Ön Kontrol
- **Hedef adaptör:** `multiprog` (`Inventronics Multi Programmer`)
- **Örnek sürücü serisi:** `EUM` (`CDCConfig.db` / `CDCAxNzConfig.db` — 233 `EUM-*` modeli desteklenir)
- **Arayüz:** `PRG-MUL2` seri COM portu (`9600` baud, `8-N-2`, `TransportKind.SerialCom`)
- **Aynı anda test edilecek T4TP adayı:** `IT 0-10 150/100-277/1A05 P67 E` (`AM53492` / `AM56792` / `AM59088` vb., [t4tp-workplace-checklist.md](file:///c:/Users/aarda/OneDrive/Belgeler/CodeProjects/BlackLightProgrammer/docs/testing/t4tp-workplace-checklist.md))

---

## Adım 1 — Port ve Bağlantı Doğrulaması
1. `BlackLightProgrammer.App.exe` uygulamasını başlatın.
2. **Brand** seçicisinden `multiprog` (`Inventronics Multi Programmer`) seçin.
3. **Dry-Run** işaretini kapatın, **Refresh** ile portları listeleyin ve `PRG-MUL2` COM portunu (`COM5` veya `COM7`) seçin.
4. **Connect** düğmesine basın; **Logs** sekmesinde `Connected port=COMx transport=SerialCom dryRun=False` satırının göründüğünü doğrulayın.

## Adım 2 — Canlı Sürücü Okuma (`Read Driver`)
1. `PRG-MUL2`'nin `1-10V` / `0-10V` programlama ucunu enerjisiz `EUM` sürücüye bağlayın.
2. **Read Driver** düğmesine basın.
3. **Logs (Capture Console)** içinde `0x3A F0 ...`, `0x21 ... 03`, `0x35 10` (`0xB9`/`0x72`), `0x35 12` (`CPU`), `0x35 0B` (`IdentityHex`) ve `0x35 20` (`Output Current %`) karelerinin aktığını doğrulayın.
4. Seçilen modelin (`EUM-*`) otomatik tanındığını, çıkış akımının (`mA`) ve aktif çalışma penceresi (`Operating Window V-I`) grafiğinin doğru görüntülendiğini onaylayın.

## Adım 3 — Akım Değişimi, Yazma ve Readback Doğrulaması
1. **Output Current (`mA`)** değerini sürücünün izin verdiği aralık içinde farklı bir değere (ör. `700 mA` -> `850 mA`) ayarlayın.
2. **Write Driver** düğmesine basın ve önizleme penceresinde yalnızca beklenen değişikliğin listelendiğini onaylayın.
3. Yazma sonrasında otomatik çalışan **Readback Verify** adımının hatasız (`Write verified cleanly` / 0 uyumsuzluk) tamamlandığını doğrulayın.
4. **Read Driver** ile tekrar okuyup yeni `mA` değerinin kalıcı yazıldığını teyit edin.

## Adım 4 — `.ini` Dışa / İçe Aktarma Testi
1. **Export File** ile güncel ayarı bir `.ini` dosyasına kaydedin.
2. Akımı değiştirip **Import File** ile az önce kaydettiğiniz `.ini` dosyasını geri yükleyin; değerlerin eksiksiz geri geldiğini doğrulayın.

## Sorun Olursa Ne Alınır?
- **Logs** sekmesindeki `Capture Console` satırlarının ekran görüntüsünü veya tam TX/RX hex dökümünü kaydedin.
- Gerekirse orijinal **Inventronics Multi Programmer (`CDCMain.exe`)** ile aynı işlemde Wireshark `usb.transfer_type == 0x03 and usb.data_len gt 2` yakalaması alın.
