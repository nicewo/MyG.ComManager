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
