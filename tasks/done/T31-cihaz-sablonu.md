# Cihaz şablonları
model: sonnet
max_turns: 40

Her seferinde register adresi aramamak için kaydedilebilir cihaz şablonu.
- Şablon: ad, not, satırlar (ad, tür [coil/giriş/holding/input], adres (Delta yazımı da olur, `ModbusAddress.cs`), biçim (`RegisterFormat.cs`), çarpan, birim). `%AppData%\MYG TECH\ComManager\sablonlar\*.json`.
- Modbus sayfasına "Cihaz şablonu" sekmesi: şablon seç, "Oku" / "Sürekli oku"; tablo: ad, değer (çarpanla ve birimle), ham, son okuma. Bitişik adresler tek istekte okunur. Okunamayan satır kırmızı olur, diğerleri sürer.
- Satır ekle/düzenle/sil, şablonu kopyala, JSON dışa/içe aktar.
- Hazır şablon verilmez (uydurma register yok), yalnız boş başlangıç.
- Gruplama, çarpan ve dosya işlemleri Core'da ve testli.

## Ortak kurallar
- Arayüz metinleri Türkçe, mevcut tema ve stil kaynakları kullanılır. Yeni NuGet paketi yalnız görev açıkça isterse.
- Kayıtlı ayar ve dosya biçimleri geriye uyumlu kalır (yeni alanlar isteğe bağlı).
- Yeni mantık arayüzden ayrı bir sınıfta olur ve test edilir.
- Kullanıcıya görünen yeni özellik README'ye 1-2 satırla eklenir. Uydurma teknik veri (register, sipariş no, arıza kodu) yazılmaz.

## Verify
`dotnet build MyG.ComManager.slnx -v q -nologo` ve `dotnet test --solution MyG.ComManager.slnx --no-build`


## Result (2026-12-24 21:49, sonnet)
Local build: dotnet ok

Cihaz şablonu sekmesi eklendi. Derleme 0 uyarı, 0 hata ile geçti ve 130 testin hepsi başarılı. Yeni testlerin ayrıca koştuğunu ve arayüzü elle denemedim. Hiçbir okuma gerçek cihazda sınanmadı, bu yüzden okuma akışı donanimda dogrulanmadi.
- **Core:** Gruplama, çarpan ve dosya işlemleri `DeviceTemplate.cs` ve `DeviceTemplateStore.cs` içinde. Bitişik veya çakışan adresler tek istekte okunur. Aralarında boşluk olan adresler ayrı istek olur, yani okunmamış adres istenmez. Geçersiz adresli satırlar listelenir, diğerleri okunmaya devam eder.
- **Dosyalar:** Şablonlar `%AppData%\MYG TECH\ComManager\sablonlar\*.json` içinde, UTF-8 ve Türkçe karakterler korunarak saklanır. Eksik alanlı eski dosyalar yüklenir, bozuk dosya atlanır ve hata mesajı gösterilir. Hazır şablon yok, "Yeni" boş bir şablon açar.
- **Arayüz:** Modbus sayfasında "Cihaz şablonu" sekmesi var. Slave, şablon seçimi, Oku, Sürekli oku, sorgu aralığı, zaman aşımı, word swap ve ASCII kipi bu sekmede. Satırlar tabloda doğrudan düzenlenir, her değişiklik şablon dosyasına kaydedilir. Okunamayan satır kırmızı olur ve üstüne gelince sebebi görünür. Yeni, Kopyala, Sil, İçe aktar ve Dışa aktar düğmeleri de var.
- **Çarpan:** Çarpan yalnızca sayısal biçimlerde uygulanır, HEX, Binary ve bitlerde uygulanmaz. Virgül ya da nokta kabul edilir.
- **Son okuma:** Bu sütun son başarılı okumanın saatini gösterir. Satır okunamazsa önceki saat kalır.
- **Ayar:** `ModbusSettings.TemplateName` isteğe bağlı yeni alan olarak eklendi, eski ayar dosyaları etkilenmez. `ModbusView` enum'una `Template` sona eklendi.
- **README:** Özelliğin satırı eklendi.
Projeler SDK tarzı olduğu için `Compile Include` gerekmedi.
STATUS: SUCCESS
Files changed: src/MyG.ComManager.Core/Modbus/DeviceTemplate.cs (yeni), src/MyG.ComManager.Core/Modbus/DeviceTemplateStore.cs (yeni), tests/MyG.ComManager.Core.Tests/DeviceTemplateTests.cs (yeni), src/MyG.ComManager/ViewModels/ModbusTemplate.cs (yeni), src/MyG.ComManager/ViewModels/ModbusViewModel.cs, src/MyG.ComManager/ViewModels/ModbusBulk.cs, src/MyG.ComManager/Services/SettingsService.cs, src/MyG.ComManager/MainWindow.xaml, src/MyG.ComManager/MainWindow.xaml.cs, README.md
Build/Test: `dotnet build MyG.ComManager.slnx -v q -nologo` → başarılı, 0 uyarı/0 hata; `dotnet test --solution MyG.ComManager.slnx --no-build` → 130/130 başarılı
Remaining: Cihazla okuma ve WPF arayüzü elle test edilmedi (donanimda dogrulanmadi); şablon sekmesinin görünümü ve satır düzenleme akışı çalıştırılıp bakılmalı.
