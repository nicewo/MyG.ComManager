# Canlı trend
model: sonnet
max_turns: 40

Cihaz şablonu sekmesindeki satırları grafikte izleme (T31 bitmiş olmalı: `tasks/done/T31-cihaz-sablonu.md`).
- Satırda "Grafik" kutusu; en çok 6 seri. Paket kullanmadan `DrawingVisual`/`OnRender` tabanlı `TrendView` denetimi: zaman ekseni (1, 5, 30 dk, 2 saat), otomatik dikey ölçek, imleçte değer, seri rengi ve son değer, duraklat.
- Bellekte seri başına en çok 20.000 örnek; eskisi atılır. Okuma hatasında çizgide boşluk olur, eski değer sürdürülmez.
- "CSV'ye kaydet": zaman damgası + seçili seriler, noktalı virgül ayırıcı, UTF-8 BOM (Türkçe Excel).
- Örnek deposu, ölçek hesabı ve CSV Core'da ve testli.

## Ortak kurallar
- Arayüz metinleri Türkçe, mevcut tema ve stil kaynakları kullanılır. Yeni NuGet paketi yalnız görev açıkça isterse.
- Kayıtlı ayar ve dosya biçimleri geriye uyumlu kalır (yeni alanlar isteğe bağlı).
- Yeni mantık arayüzden ayrı bir sınıfta olur ve test edilir.
- Kullanıcıya görünen yeni özellik README'ye 1-2 satırla eklenir. Uydurma teknik veri (register, sipariş no, arıza kodu) yazılmaz.

## Verify
`dotnet build MyG.ComManager.slnx -v q -nologo` ve `dotnet test --solution MyG.ComManager.slnx --no-build`
