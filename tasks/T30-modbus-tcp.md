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
