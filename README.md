# SmfClaw

โปรแกรมเก็บกระทู้จากเว็บบอร์ด SMF 2.0 (Simple Machines Forum) เป็นไฟล์ HTML ไว้อ่านแบบออฟไลน์

*Saves topics and boards from SMF 2.0 forums as static HTML for offline reading. The window is in Thai; the command line is in English.*

## ดาวน์โหลด

ดูที่ [Releases](https://github.com/lkt-th/SmfClaw/releases/latest) ใช้กับ Windows 64-bit ไม่ต้องติดตั้ง .NET

- **SmfClaw.Ui.exe**: แบบหน้าต่าง
- **SmfClaw.exe**: แบบ command line

ไฟล์ไม่ได้เซ็นรับรอง Windows จึงอาจเตือนตอนเปิดครั้งแรก

## ความสามารถ

- โหลดรายกระทู้หรือทั้งบอร์ด หยุดแล้วโหลดต่อได้
- เข้าสู่ระบบแล้วจำ session ไว้ โดยไม่เก็บรหัสผ่าน
- เลือกโหลดภาพและไฟล์แนบได้ (ปิดไว้เป็นค่าเริ่มต้น)
- แสดงความเร็ว เวลาที่เหลือ และรายการกระทู้ที่โหลดแล้ว
- รองรับเว็บบอร์ดไทยที่ใช้ TIS-620 / Windows-874

## วิธีใช้แบบหน้าต่าง

1. เปิด `SmfClaw.Ui.exe` ใส่ที่อยู่เว็บแล้วเข้าสู่ระบบ หรือเลือกใช้โดยไม่เข้าสู่ระบบ
2. วางเลขหรือลิงก์กระทู้ แล้วกด "ดาวน์โหลด"
3. ดับเบิลคลิกกระทู้ในรายการด้านล่างเพื่อเปิดอ่าน

ไฟล์เก็บไว้ที่ `C:\SmfClaw` เปลี่ยนได้ในหน้าต่าง

## วิธีใช้แบบ command line

เปิด `SmfClaw.exe` แล้วพิมพ์คำสั่ง:

    /login
    /topic 12345
    /topic 12345 --include-images
    /topic 12345 --refresh
    /board 5 --max-topics 10

หรือสั่งครั้งเดียวจบ:

    SmfClaw topic https://example.com/webboard/index.php 12345 --out C:\SmfClaw

ดูตัวเลือกทั้งหมดด้วย `SmfClaw --help`

## ข้อควรระวัง

- โหลดเฉพาะเนื้อหาที่คุณมีสิทธิ์เข้าถึง และอย่าเผยแพร่กระทู้จากบอร์ดเฉพาะสมาชิก
- โปรแกรมเว้นช่วงระหว่าง request เพื่อไม่ให้เว็บทำงานหนัก การลดค่านี้อาจทำให้ถูกบล็อก
- โฟลเดอร์ `%APPDATA%\SmfClaw` มี cookie สำหรับเข้าบัญชีของคุณ อย่าส่งให้คนอื่น

## Build

ต้องมี .NET SDK 10 ขึ้นไป ส่วนเทสต์ใช้ Python

    dotnet build ui                  # ทั้งแบบหน้าต่างและ command line (Windows)
    dotnet build                     # เฉพาะ command line
    python tests/run_tests.py

## License

[MIT](LICENSE)
