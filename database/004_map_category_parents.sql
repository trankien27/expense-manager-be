-- Run after 003_category_parent.sql to auto-map existing flat categories into standard parent groups.
-- Idempotent: only maps categories that currently have ParentId IS NULL and have no children of their own.
BEGIN;

DO $$
DECLARE
    fund_rec RECORD;
    rule_rec RECORD;
    parent_uuid uuid;
    has_matches boolean;
BEGIN
    CREATE TEMP TABLE _cat_parent_rules (
        kind text NOT NULL,
        parent_name text NOT NULL,
        child_pattern text NOT NULL
    ) ON COMMIT DROP;

    INSERT INTO _cat_parent_rules (kind, parent_name, child_pattern) VALUES
        -- Chi tiêu (expense)
        ('expense', 'Ăn uống', '^(đi chợ|siêu thị|thực phẩm|tạp hóa|ăn sáng|ăn trưa|ăn tối|ăn tiệm|nhà hàng|quán ăn|cơm trưa|đồ ăn|cà phê|cafe|trà sữa|đồ uống)$'),
        ('expense', 'Hóa đơn', '^(điện nước|tiền điện|điện|tiền nước|nước|gas|internet|wifi|truyền hình|tivi|điện thoại|sim|cước phí)$'),
        ('expense', 'Nhà cửa', '^(thuê nhà|tiền nhà|nội thất|đồ gia dụng|gia dụng|đồ đạc|sửa chữa|bảo dưỡng|bảo trì|giúp việc|dịch vụ sinh hoạt)$'),
        ('expense', 'Di chuyển', '^(xăng|xăng xe|gửi xe|rửa xe|sửa xe|bảo dưỡng xe|taxi|thuê xe|xe buýt|đi lại|vận chuyển)$'),
        ('expense', 'Mua sắm', '^(trang phục|quần áo|thời trang|giày dép|giày|phụ kiện|làm đẹp|mỹ phẩm|spa|shopping)$'),
        ('expense', 'Sức khỏe', '^(y tế|thuốc|khám chữa|khám bệnh|bảo hiểm|thể thao|gym|tập luyện)$'),
        ('expense', 'Gia đình', '^(con cái|trẻ em|em bé|sữa|đồ chơi|tiêu vặt|quà tặng|biếu tặng|tặng quà|hiếu hỉ|cưới xin|ma chay|thăm hỏi)$'),
        ('expense', 'Học tập', '^(giáo dục|học phí|học hành|sách vở|phát triển bản thân)$'),
        ('expense', 'Giải trí', '^(vui chơi|hưởng thụ|phim ảnh|xem phim|ca nhạc|âm nhạc|du lịch|nghỉ dưỡng|giao lưu|quan hệ)$'),
        ('expense', 'Chi khác', '^(cho vay|trả nợ|mua tài sản|tài sản|ngân hàng|chuyển khoản|trả góp|quỹ nhóm|tiền ra)$'),
        -- Thu nhập (income)
        ('income', 'Lương', '^(thu nhập|tiền công)$'),
        ('income', 'Thưởng', '^(thù lao|hoa hồng)$'),
        ('income', 'Thu khác', '^(kinh doanh|bán hàng|hoàn tiền|hoàn trả|tiền lãi|lãi tiết kiệm|tiết kiệm|được cho|thu nợ|đi vay|tiền vào)$');

    FOR fund_rec IN SELECT "Id" FROM funds LOOP
        FOR rule_rec IN SELECT kind, parent_name, child_pattern FROM _cat_parent_rules LOOP
            SELECT EXISTS (
                SELECT 1
                FROM categories c
                WHERE c."FundId" = fund_rec."Id"
                  AND c."Kind" = rule_rec.kind
                  AND c."ParentId" IS NULL
                  AND lower(trim(c."Name")) <> lower(rule_rec.parent_name)
                  AND lower(trim(c."Name")) ~ rule_rec.child_pattern
                  AND NOT EXISTS (
                      SELECT 1 FROM categories ch
                      WHERE ch."FundId" = fund_rec."Id" AND ch."ParentId" = c."Id"
                  )
            ) INTO has_matches;

            IF NOT has_matches THEN
                CONTINUE;
            END IF;

            SELECT "Id" INTO parent_uuid
            FROM categories
            WHERE "FundId" = fund_rec."Id"
              AND "Kind" = rule_rec.kind
              AND "ParentId" IS NULL
              AND lower(trim("Name")) = lower(rule_rec.parent_name)
            ORDER BY ("ArchivedAt" IS NOT NULL), "Id"
            LIMIT 1;

            IF parent_uuid IS NULL THEN
                parent_uuid := gen_random_uuid();
                INSERT INTO categories ("Id", "FundId", "ParentId", "Name", "Kind", "ArchivedAt")
                VALUES (parent_uuid, fund_rec."Id", NULL, rule_rec.parent_name, rule_rec.kind, NULL);
            END IF;

            UPDATE categories c
            SET "ParentId" = parent_uuid
            WHERE c."FundId" = fund_rec."Id"
              AND c."Kind" = rule_rec.kind
              AND c."ParentId" IS NULL
              AND c."Id" <> parent_uuid
              AND lower(trim(c."Name")) ~ rule_rec.child_pattern
              AND NOT EXISTS (
                  SELECT 1 FROM categories ch
                  WHERE ch."FundId" = fund_rec."Id" AND ch."ParentId" = c."Id"
              );
        END LOOP;
    END LOOP;
END $$;

COMMIT;
