import React from 'react';
import ReactDOM from 'react-dom/client';
import { BrowserRouter } from 'react-router-dom';
import { ConfigProvider } from 'antd';
import zhCN from 'antd/locale/zh_CN';
import App from './App';
import { AuthProvider } from './auth/AuthContext';
import 'antd/dist/reset.css';
import './operations/workspace.css';

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <ConfigProvider locale={zhCN} theme={{ token: {
      colorPrimary: '#00786c', colorLink: '#00786c', colorText: '#172e3b', colorBgLayout: '#f3f6f8',
      borderRadius: 7, fontFamily: 'Inter, system-ui, "PingFang SC", "Microsoft YaHei", sans-serif',
    }, components: { Table: { headerBg: '#f6f9fa', headerColor: '#536b77' } } }}>
      <BrowserRouter>
        <AuthProvider>
          <App />
        </AuthProvider>
      </BrowserRouter>
    </ConfigProvider>
  </React.StrictMode>,
);