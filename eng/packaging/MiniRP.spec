Name: minirp
Version: %{minirp_version}
Release: 1
Summary: MiniRP chat workspace
License: MIT
Requires: glibc >= 2.38, libgcc, libstdc++ >= 13.2, libatomic, libgomp, libva, libicu, openldap, ca-certificates, openssl-libs, zlib
Recommends: xdg-utils, zenity, gtk3, nss, nspr, cups-libs, mesa-libgbm, alsa-lib, ffmpeg, poppler-utils, python3-img2pdf
%if !0%{?minirp_qemu_bundled}
Recommends: qemu-system-aarch64-core
%endif
%if 0%{?minirp_qemu_glib}
Requires: glib2
%endif
%if 0%{?minirp_qemu_slirp}
Requires: libslirp
%endif
Requires: libssl.so.3()(64bit), libcrypto.so.3()(64bit)
AutoReqProv: no
%global __os_install_post %{nil}
%global _build_id_links none
%global _buildhost minirp-build
%global _binary_payload w9.xzdio

%description
MiniRP desktop app with a local WebUI.

%install
mkdir -p "%{buildroot}"
cp -a "%{minirp_payload}/." "%{buildroot}/"

%files
%license /usr/share/licenses/minirp/LICENSE
/usr/lib/minirp
/usr/bin/minirp
/usr/share/applications/minirp.desktop
/usr/share/icons/hicolor/256x256/apps/minirp.png
