# Inventronics T4TP (Faz 2) — İşyeri Donanım Doğrulama Kontrol Listesi

Bu liste, kurulum gerektirmeyen `dist\BlackLightProgrammer\` paketiyle iş yeri bilgisayarında (`.NET 8` veya `Tuner4TRONIC` kurulu olmadan) yapılacak Inventronics / OSRAM (T4TP) doğrulamalarını kapsar.

## Ön Hazırlık
- `dist\BlackLightProgrammer\` klasörünü iş yeri PC'sine kopyalayın (`adapters\t4tp\`, `vendors\t4tp\` dahil) ve `BlackLightProgrammer.App.exe` dosyasını çalıştırın.
- `Brand` seçicisinden **`t4tp`** seçildiğinde > 1.200 modelin yüklendiğini doğrulayın.
- **Settings → Adapters & Port Bindings** veya üst araç çubuğundan `COM5` / `COM7` FTDI portlarını bağlayın.

## 1. Web Portalı Olmadan Sıfırdan `.osrtup` Oluşturma & Düzenleme
- [ ] **Sıfırdan üretim dosyası:** Model kataloğundan `AM52320` seçin, `cur.0` akım değerini `700 mA` → `850 mA` yapın, **Export File...** ile `test-850mA.osrtup` kaydedin.
- [ ] Kaydedilen `test-850mA.osrtup` dosyasını **Import File...** ile geri açın ve akım değerinin `850 mA` olarak geldiğini doğrulayın.
- [ ] **Mevcut gerçek dosyayı açma:** `600mA.osrtup` dosyasını **Import File...** ile açın (`Model: AM52320`, `cur.0: 600 mA`, `opmode: Adjustable Dimming` gelmeli), `650 mA` yapıp yeni `.osrtup` olarak dışa aktarın.

## 2. Dry-Run Önizleme ve Güvenlik Korumaları
- [ ] **Dry-Run** kutucuğunu işaretleyip `COM7` (`SerialCom`) üzerinden **Connect → Read Driver → Write Driver → Read Driver → Write Programmer → Read Programmer** adımlarını çalıştırın; Capture Console'da `t4tp` TX/RX/INFO karelerini doğrulayın.
- [ ] Aralık dışı akım (ör. `1 mA`) girildiğinde **Write Preview & Safety Check** veya T4TP doğrulamasının yazmayı engellediğini doğrulayın.

## 3. Canlı Donanım Testleri
- [ ] **PRG-MUL2 (`1-10V`, `INV1TO10`):** `AM52320` veya uyumlu sürücüyü bağlayın (`Dry-Run` kapalı) → **Read Driver** ile mevcut ayarı okuyun → akımı değiştirip **Write Driver** ile yazın ve otomatik readback doğrulamasını kontrol edin.
- [ ] **PRG-MUL2 Çevrimdışı Bellek (`INV1TO10OFF`):** **Write Programmer** / **Read Programmer** adımlarıyla çevrimdışı programlayıcı belleğini yazıp geri okuyun.
- [ ] **PRG-MUL2 (`DALI`, `INVDALI`):** `COMx` + DALI destekli sürücü ile **Connect (`DaliBus`) → Read Driver → Write Driver** testini yapın.
- [ ] **OT Programmer (`OSRSER`):** `otprog` tipindeki OSRAM/Inventronics sürücü ile `COMx` (`SerialCom`) üzerinden **Read Driver → Write Driver** çalıştırın.
- [ ] **DALI Magic (`DALI`):** `Refresh` ile DALI Magic arayüzünün listelendiğini görün → bağlanıp **Read Driver → Write Driver** doğrulayın (DALI bus beslemesinin açık ve PROG+/PROG- doğru bağlı olduğundan emin olun).
- [ ] **FEIG NFC (`NFC`):** `Refresh` ile FEIG okuyucunun (`Serial Hex ID`) listelendiğini görün. **UYARI:** NFC programlama öncesinde sürücünün şebeke enerjisinin (`AC Mains`) **KESİNLİKLE KAPALI** olduğundan emin olun; enerjili durumda `ReturnCode 314 (NFCECGPowerIsON)` güvenlik uyarısı vermelidir.
