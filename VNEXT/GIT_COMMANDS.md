# دليل Git والـ ALM لمشروع VNEXTInternshipCRM

## 1. الهيكل المفصول الجديد (في `C:\Users\ahmad\Projects\VNEXT\`)

تم فصل المشروع إلى **3 مستودعات Git مستقلة** كما طلب المراجع:

1. **`VNEXTInternshipCRM.Plugins`** — كود **C# Plugins & Custom APIs & Unit Tests** فقط (`net462`).
2. **`VNEXTInternshipCRM.Solution`** — ملفات **Power Apps Solution (`vn` v1.1.0.5)** المفكوكة + نسخ JS المقروءة + سكربت التحزيم فقط (بدون أي ملف `.cs` أو `.sln`).
3. **`VNEXTInternshipCRM.M4`** — كود **M4** (`pcf/DealHealthPanel` و `codeapp/`).

*(كما تم تنظيف مجلد `New folder (10)` على سطح المكتب ليحتوي على ملفات الـ Solution النقية فقط بعد فصل مجلدات الـ C# منه).*

---

## 2. أوامر Git الأساسية عند التعديل أو العرض أمام المراجع

ادخل إلى مجلد المستودع المطلوب (مثلاً `VNEXTInternshipCRM.Plugins`):

```powershell
cd C:\Users\ahmad\Projects\VNEXT\VNEXTInternshipCRM.Plugins
git status                  # عرض الملفات المعدلة
git add .                   # تجهيز جميع التغييرات للـ Commit
git commit -m "وصف التعديل"  # حفظ نسخة في التاريخ (Commit)
```

---

## 3. كيفية الربط والرفع على GitHub (`git push`) لأول مرة

1. أنشئ مستودعاً فارغاً (Empty Repository — بدون README) على GitHub (مثلاً باسم `VNEXTInternshipCRM-Plugins`) لكل مشروع تريد رفعه.
2. نفّذ هذه الأوامر مرة واحدة فقط لربط المجلد المحلي بـ GitHub ورفعه:

```powershell
# مثال لمستودع Plugins:
cd C:\Users\ahmad\Projects\VNEXT\VNEXTInternshipCRM.Plugins
git remote add origin https://github.com/ahmadhoussein7/VNEXTInternshipCRM-Plugins.git
git push -u origin main --tags
```

```powershell
# مثال لمستودع Solution:
cd C:\Users\ahmad\Projects\VNEXT\VNEXTInternshipCRM.Solution
git remote add origin https://github.com/ahmadhoussein7/VNEXTInternshipCRM-Solution.git
git push -u origin main --tags
```

```powershell
# مثال لمستودع M4:
cd C:\Users\ahmad\Projects\VNEXT\VNEXTInternshipCRM.M4
git remote add origin https://github.com/ahmadhoussein7/VNEXTInternshipCRM-M4.git
git push -u origin main --tags
```

3. **في المرات القادمة** بعد أي تعديل يكفي فقط:
```powershell
git add .
git commit -m "update ..."
git push
```

---

## 4. أوامر البناء والاختبار السريعة أمام المراجع

```powershell
# 1) بناء واختبار C# Plugins:
cd C:\Users\ahmad\Projects\VNEXT\VNEXTInternshipCRM.Plugins
dotnet build VNEXTInternshipCRM.Plugins.sln -c Release
dotnet run --project tests\VNEXTInternshipCRM.Runner\VNEXTInternshipCRM.Runner.csproj -c Release

# 2) فحص وتحزيم Power Apps Solution (يولّد dist\vn_1_1_0_5.zip):
cd C:\Users\ahmad\Projects\VNEXT\VNEXTInternshipCRM.Solution
powershell -ExecutionPolicy Bypass -File .\scripts\pack-solution.ps1
```
