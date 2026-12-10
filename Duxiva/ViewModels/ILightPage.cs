namespace Duxiva.ViewModels;

/// <summary>标记接口：该页面使用浅色主题（如「编辑个人资料」）。MainView 会切换主题和状态栏颜色。</summary>
public interface ILightPage;

/// <summary>标记接口：该页面固定深色（开始界面、登录表单），不随全局浅色主题变化。</summary>
public interface IDarkPage;
