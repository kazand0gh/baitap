using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using WindowsFormsApp1.DTO;

namespace WindowsFormsApp1.DAL
{
    public class BilliardsDAL
    {
        // Lấy danh sách bàn bida
        public List<BanBidaDTO> LayDanhSachBan()
        {
            List<BanBidaDTO> list = new List<BanBidaDTO>();
            using (SqlConnection conn = DBConnect.GetConnection())
            {
                conn.Open();
                SqlCommand cmd = new SqlCommand("SELECT * FROM BanBida", conn);
                SqlDataReader reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    list.Add(new BanBidaDTO
                    {
                        MaBan = (int)reader["MaBan"],
                        TenBan = reader["TenBan"].ToString(),
                        LoaiBan = reader["LoaiBan"].ToString(),
                        GiaTheoGio = (decimal)reader["GiaTheoGio"],
                        TrangThai = reader["TrangThai"].ToString()
                    });
                }
            }
            return list;
        }

        // Mở bàn bida mới
        public bool MoBan(int maBan)
        {
            using (SqlConnection conn = DatabaseBilliards.GetConnection())
            {
                conn.Open();
                SqlTransaction trans = conn.BeginTransaction();
                try
                {
                    string sqlHD = @"INSERT INTO HoaDon (MaBan, GioBatDau, TienGioChoi, TienDichVu, TrangThai) 
                                     VALUES (@MaBan, GETDATE(), 0, 0, 0)";
                    SqlCommand cmdHD = new SqlCommand(sqlHD, conn, trans);
                    cmdHD.Parameters.AddWithValue("@MaBan", maBan);
                    cmdHD.ExecuteNonQuery();

                    string sqlBan = "UPDATE BanBida SET TrangThai = N'Đang chơi' WHERE MaBan = @MaBan";
                    SqlCommand cmdBan = new SqlCommand(sqlBan, conn, trans);
                    cmdBan.Parameters.AddWithValue("@MaBan", maBan);
                    cmdBan.ExecuteNonQuery();

                    trans.Commit();
                    return true;
                }
                catch
                {
                    trans.Rollback();
                    return false;
                }
            }
        }

        // Lấy Mã Hóa Đơn chưa thanh toán của bàn
        public int LayMaHDChuaThanhToan(int maBan)
        {
            using (SqlConnection conn = DatabaseBilliards.GetConnection())
            {
                conn.Open();
                string sql = "SELECT ISNULL(MAX(MaHD), 0) FROM HoaDon WHERE MaBan = @MaBan AND TrangThai = 0";
                SqlCommand cmd = new SqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("@MaBan", maBan);
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        // Gọi Đồ uống / Thuê gậy (Thêm mới hoặc tăng số lượng)
        public bool GoiDichVu(int maHD, int maDV, int soLuong, decimal donGia)
        {
            using (SqlConnection conn = DatabaseBilliards.GetConnection())
            {
                conn.Open();
                string sql = @"IF EXISTS (SELECT 1 FROM ChiTietHoaDon WHERE MaHD = @MaHD AND MaDV = @MaDV)
                                 UPDATE ChiTietHoaDon SET SoLuong = SoLuong + @SoLuong WHERE MaHD = @MaHD AND MaDV = @MaDV
                               ELSE
                                 INSERT INTO ChiTietHoaDon (MaHD, MaDV, SoLuong, DonGia) VALUES (@MaHD, @MaDV, @SoLuong, @DonGia)";
                SqlCommand cmd = new SqlCommand(sql, conn);
                cmd.Parameters.AddWithValue("@MaHD", maHD);
                cmd.Parameters.AddWithValue("@MaDV", maDV);
                cmd.Parameters.AddWithValue("@SoLuong", soLuong);
                cmd.Parameters.AddWithValue("@DonGia", donGia);
                return cmd.ExecuteNonQuery() > 0;
            }
        }

        // TÍNH TIỀN & THANH TOÁN (SqlTransaction + Làm tròn block 15 phút + Bỏ qua trừ kho thuê gậy)
        public bool ThanhToan(int maHD, int maBan, out string thongTinHoaDon, out string errorMessage)
        {
            thongTinHoaDon = "";
            errorMessage = "";
            using (SqlConnection conn = DatabaseBilliards.GetConnection())
            {
                conn.Open();
                SqlTransaction trans = conn.BeginTransaction();
                try
                {
                    // 1. Lấy Giờ bắt đầu và Giá theo giờ
                    string sqlGet = @"SELECT hd.GioBatDau, b.GiaTheoGio 
                                      FROM HoaDon hd JOIN BanBida b ON hd.MaBan = b.MaBan 
                                      WHERE hd.MaHD = @MaHD";
                    SqlCommand cmdGet = new SqlCommand(sqlGet, conn, trans);
                    cmdGet.Parameters.AddWithValue("@MaHD", maHD);

                    DateTime gioBatDau = DateTime.Now;
                    decimal giaTheoGio = 0;
                    using (SqlDataReader reader = cmdGet.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            gioBatDau = Convert.ToDateTime(reader["GioBatDau"]);
                            giaTheoGio = Convert.ToDecimal(reader["GiaTheoGio"]);
                        }
                    }

                    DateTime gioKetThuc = DateTime.Now;
                    double tongPhut = (gioKetThuc - gioBatDau).TotalMinutes;

                    // Làm tròn lên theo block 15 phút (tối thiểu 1 block = 15 phút = 0.25 giờ)
                    int soBlock15Phut = (int)Math.Ceiling(tongPhut / 15.0);
                    if (soBlock15Phut < 1) soBlock15Phut = 1;

                    double soGioTinhTien = soBlock15Phut * 0.25;
                    decimal tienGioChoi = (decimal)soGioTinhTien * giaTheoGio;

                    // 2. Lấy danh sách dịch vụ đã gọi & Trừ tồn kho
                    string sqlDV = @"SELECT ct.MaDV, ct.SoLuong, ct.DonGia, dv.TenDV, dv.TonKho 
                                     FROM ChiTietHoaDon ct JOIN MenuDichVu dv ON ct.MaDV = dv.MaDV 
                                     WHERE ct.MaHD = @MaHD";
                    SqlCommand cmdDV = new SqlCommand(sqlDV, conn, trans);
                    cmdDV.Parameters.AddWithValue("@MaHD", maHD);

                    DataTable dtDV = new DataTable();
                    SqlDataAdapter da = new SqlDataAdapter(cmdDV);
                    da.Fill(dtDV);

                    decimal tienDichVu = 0;
                    foreach (DataRow row in dtDV.Rows)
                    {
                        int maDV = Convert.ToInt32(row["MaDV"]);
                        int soLuong = Convert.ToInt32(row["SoLuong"]);
                        int tonKho = Convert.ToInt32(row["TonKho"]);
                        string tenDV = row["TenDV"].ToString();
                        decimal donGia = Convert.ToDecimal(row["DonGia"]);

                        tienDichVu += soLuong * donGia;

                        // Bỏ qua trừ kho nếu là dịch vụ "Thuê gậy"
                        if (!tenDV.ToLower().Contains("thuê gậy"))
                        {
                            if (tonKho < soLuong)
                            {
                                trans.Rollback();
                                errorMessage = $"Mặt hàng [{tenDV}] không đủ trong kho! (Tồn kho: {tonKho}, Khách gọi: {soLuong})";
                                return false;
                            }

                            string sqlTruKho = "UPDATE MenuDichVu SET TonKho = TonKho - @SoLuong WHERE MaDV = @MaDV";
                            SqlCommand cmdKho = new SqlCommand(sqlTruKho, conn, trans);
                            cmdKho.Parameters.AddWithValue("@SoLuong", soLuong);
                            cmdKho.Parameters.AddWithValue("@MaDV", maDV);
                            cmdKho.ExecuteNonQuery();
                        }
                    }

                    // 3. Cập nhật Hóa Đơn
                    string sqlUpdateHD = @"UPDATE HoaDon 
                                           SET GioKetThuc = GETDATE(), TienGioChoi = @TienGio, TienDichVu = @TienDV, TrangThai = 1 
                                           WHERE MaHD = @MaHD";
                    SqlCommand cmdUpdateHD = new SqlCommand(sqlUpdateHD, conn, trans);
                    cmdUpdateHD.Parameters.AddWithValue("@TienGio", tienGioChoi);
                    cmdUpdateHD.Parameters.AddWithValue("@TienDV", tienDichVu);
                    cmdUpdateHD.Parameters.AddWithValue("@MaHD", maHD);
                    cmdUpdateHD.ExecuteNonQuery();

                    // 4. Trả bàn về "Trống"
                    string sqlTraBan = "UPDATE BanBida SET TrangThai = N'Trống' WHERE MaBan = @MaBan";
                    SqlCommand cmdTraBan = new SqlCommand(sqlTraBan, conn, trans);
                    cmdTraBan.Parameters.AddWithValue("@MaBan", maBan);
                    cmdTraBan.ExecuteNonQuery();

                    trans.Commit();

                    decimal tongCong = tienGioChoi + tienDichVu;
                    thongTinHoaDon = $"Số giờ tính tiền: {soGioTinhTien} giờ ({soBlock15Phut} block 15p)\n" +
                                     $"Tiền giờ chơi: {tienGioChoi:N0} VNĐ\n" +
                                     $"Tiền dịch vụ: {tienDichVu:N0} VNĐ\n" +
                                     $"TỔNG THANH TOÁN: {tongCong:N0} VNĐ";
                    return true;
                }
                catch (Exception ex)
                {
                    trans.Rollback();
                    errorMessage = ex.Message;
                    return false;
                }
            }
        }
    }
}