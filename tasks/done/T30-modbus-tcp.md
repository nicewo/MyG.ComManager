# Modbus TCP
model: sonnet
max_turns: 40

Modbus sayfası yalnız seri portla çalışıyor. Modbus TCP ekle.
- Önce `src/MyG.ComManager.Core/Modbus/ModbusMaster.cs` ve `src/MyG.ComManager/ViewModels/ModbusViewModel.cs` oku. Çekirdeğe MBAP çerçeveli TCP istemcisi ekle: işlem no, birim no, uzunluk doğrulaması, parçalı cevap, zaman aşımı, istisna kodu, kopunca sonraki istekte yeniden bağlanma. Mevcut master'ın okuma/yazma arayüzünü ortak kullan; seri davranışı değişmesin.
- Modbus sekmesinde bağlantı seçimi: "Seri port" (varsayılan) / "TCP" → IP, port (502), birim no, bağlan/kes. Son TCP adresi ayarlara kaydedilir.
- Okuma, yazma, sürekli okuma ve toplu aktarım TCP'de de çalışır. Otomatik algıla, ASCII ve MKS TCP seçiliyken pasif olur ve nedeni ipucunda yazar.
- Testler: yerel `TcpListener` ile sahte sunucu; okuma, yazma, parçalı cevap, yanlış işlem no, istisna, zaman aşımı, yeniden bağlanma.

## Ortak kurallar
- Arayüz metinleri Türkçe, mevcut tema ve stil kaynakları kullanılır. Yeni NuGet paketi yalnız görev açıkça isterse.
- Kayıtlı ayar ve dosya biçimleri geriye uyumlu kalır (yeni alanlar isteğe bağlı).
- Yeni mantık arayüzden ayrı bir sınıfta olur ve test edilir.
- Kullanıcıya görünen yeni özellik README'ye 1-2 satırla eklenir. Uydurma teknik veri (register, sipariş no, arıza kodu) yazılmaz.

## Verify
`dotnet build MyG.ComManager.slnx -v q -nologo` ve `dotnet test --solution MyG.ComManager.slnx --no-build`


## Result (2026-12-24 21:44, sonnet)
Local build: dotnet ok

  - Parçalı cevaplar toplanıyor.
  - İstisna kodu çözülüyor.
  - Zaman aşımında o ana kadar gelen baytlar kayda geçiyor.
- **Hata davranışı:** İşlem no, birim no veya uzunluk tutmazsa sonuç "uyumsuz cevap" oluyor ve bağlantı kapatılıyor. Zaman aşımında da bağlantı yenileniyor, böylece geç gelen cevap sonraki isteği bozmuyor.
- **Yeniden bağlanma:** Bağlantı kopmuşsa sonraki istekte kayıtlı adrese yeniden bağlanıyor. Eski bir bağlantıda hiç bayt alınmadan kopma görülürse isteği bir kez yeniden gönderiyor. Cihaz isteği işleyip cevap vermeden kapanırsa yazma isteği iki kez gidebilir.
- **Sekme:** "Bağlantı" seçici eklendi: Seri port (varsayılan) / TCP. TCP'de IP, port (502) ve Bağlan/Kes görünüyor. Birim no olarak mevcut Slave kutusu kullanılıyor, ayrı bir alan açmadım.
- **Ayarlar:** `Connection`, `TcpHost` ve `TcpPort` ayarlara isteğe bağlı alan olarak eklendi, eski ayar dosyaları okunmaya devam ediyor. Son TCP adresi kaydediliyor.
- **Kapsam:** Okuma, yazma, sürekli okuma ve toplu aktarım TCP'de de çalışıyor.
- **Pasif olanlar:** ASCII kipi, yankı atlama ve Otomatik algıla sekmesi (MKS dahil) TCP'de pasif. Nedeni ipucunda yazıyor.
- **README:** Modbus TCP için bir satır eklendi.
- **Testler:** `ModbusTcpTests` yerel `TcpListener` ile 12 test içeriyor: okuma, yazma, parçalı cevap, yanlış işlem no, yanlış uzunluk, yanlış birim no, istisna, zaman aşımı (boş ve kısmi cevap), kopma sonrası ve zaman aşımı sonrası yeniden bağlanma, bağlantı reddi, bağlanmadan istek.
STATUS: SUCCESS
Files changed: src/MyG.ComManager.Core/Modbus/ModbusTcpClient.cs (yeni), tests/MyG.ComManager.Core.Tests/ModbusTcpTests.cs (yeni), src/MyG.ComManager/ViewModels/ModbusViewModel.cs, src/MyG.ComManager/ViewModels/ModbusBulk.cs, src/MyG.ComManager/ViewModels/MainViewModel.cs, src/MyG.ComManager/Services/SettingsService.cs, src/MyG.ComManager/MainWindow.xaml, README.md
Build/Test: `dotnet build MyG.ComManager.slnx -v q -nologo` başarılı (0 uyarı, 0 hata); `dotnet test --solution MyG.ComManager.slnx --no-build` 110/110 geçti
Remaining: Arayüz çalıştırılıp görsel olarak denenmedi ve gerçek bir Modbus TCP cihazıyla test edilmedi (donanimda dogrulanmadi). Unit 0 (yayın) TCP'de cevap beklenerek gönderiliyor; cevap gelmezse zaman aşımında "Yayın" sayılıyor.
